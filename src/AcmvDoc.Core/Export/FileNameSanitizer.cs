using System.Text;
using System.Text.RegularExpressions;

namespace AcmvDoc.Core.Export;

/// <summary>
/// Produces safe cross-platform (Windows & macOS) filenames from Revit sheet metadata.
/// </summary>
public static partial class FileNameSanitizer
{
    private const int DefaultMaxLength = 140;

    private static readonly HashSet<char> InvalidChars =
    [
        '<', '>', ':', '"', '/', '\\', '|', '?', '*', '\0'
    ];

    private static readonly HashSet<string> WindowsReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    [GeneratedRegex(@"[\s_]+", RegexOptions.Compiled)]
    private static partial Regex MultiSeparatorRegex();

    public static string Sanitize(string? rawName, string fallback = "Untitled", int maxLength = DefaultMaxLength)
    {
        if (string.IsNullOrWhiteSpace(rawName))
            return fallback;

        var sb = new StringBuilder(rawName.Length);
        foreach (var ch in rawName.Trim())
        {
            if (InvalidChars.Contains(ch) || char.IsControl(ch))
            {
                sb.Append('_');
            }
            else
            {
                sb.Append(ch);
            }
        }

        var normalized = MultiSeparatorRegex().Replace(sb.ToString(), "_").Trim('_', '.', ' ');
        if (string.IsNullOrWhiteSpace(normalized))
            return fallback;

        if (WindowsReservedNames.Contains(normalized))
            normalized = $"_{normalized}";

        if (maxLength > 0 && normalized.Length > maxLength)
            normalized = normalized[..maxLength].TrimEnd('_', '.', ' ');

        return string.IsNullOrEmpty(normalized) ? fallback : normalized;
    }

    public static string FormatSheetFileName(
        string pattern,
        string sheetNumber,
        string sheetName,
        string? revision)
    {
        var safeNumber = Sanitize(sheetNumber, "SHEET");
        var safeName = Sanitize(sheetName, "Unnamed");
        var safeRev = string.IsNullOrWhiteSpace(revision) ? "R0" : Sanitize(revision, "R0");

        var effectivePattern = string.IsNullOrWhiteSpace(pattern)
            ? "{SheetNumber}_{SheetName}_{Revision}"
            : pattern;

        var expanded = effectivePattern
            .Replace("{SheetNumber}", safeNumber, StringComparison.OrdinalIgnoreCase)
            .Replace("{SheetName}", safeName, StringComparison.OrdinalIgnoreCase)
            .Replace("{Revision}", safeRev, StringComparison.OrdinalIgnoreCase);

        return Sanitize(expanded, safeNumber);
    }
}
