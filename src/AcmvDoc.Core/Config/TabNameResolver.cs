using System.Text;

namespace AcmvDoc.Core.Config;

/// <summary>
/// Validates and loads the user-configurable Revit ribbon tab name from %AppData%\AcmvDoc\tab-name.txt.
/// Falls back to <see cref="DefaultTabName"/> ("ACMV") whenever the file is missing, unreadable, empty,
/// exceeds <see cref="MaxLength"/> characters, or contains control characters.
/// </summary>
public static class TabNameResolver
{
    public const string DefaultTabName = "ACMV";
    public const int MaxLength = 30;
    public const string TabNameFileName = "tab-name.txt";

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly UnicodeEncoding StrictUtf16Le = new(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true);
    private static readonly UnicodeEncoding StrictUtf16Be = new(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true);

    /// <summary>
    /// Validates and normalizes a raw tab name string.
    /// Returns true with the trimmed name if valid; otherwise returns false and outputs <see cref="DefaultTabName"/>.
    /// </summary>
    public static bool TryNormalize(string? rawValue, out string normalized)
    {
        normalized = DefaultTabName;

        if (rawValue is null)
        {
            return false;
        }

        // Strip leading UTF-16/UTF-8 BOM character (U+FEFF) if present, then trim outer whitespace/newlines.
        var trimmed = rawValue.TrimStart('\uFEFF').Trim();

        if (trimmed.Length == 0 || trimmed.Length > MaxLength)
        {
            return false;
        }

        foreach (var ch in trimmed)
        {
            if (char.IsControl(ch))
            {
                return false;
            }
        }

        normalized = trimmed;
        return true;
    }

    /// <summary>
    /// Resolves a raw tab name string to a valid ribbon tab name, falling back to <see cref="DefaultTabName"/>.
    /// </summary>
    public static string Resolve(string? rawValue)
    {
        return TryNormalize(rawValue, out var normalized) ? normalized : DefaultTabName;
    }

    /// <summary>
    /// Decodes raw file bytes (UTF-16LE BOM, UTF-16BE BOM, UTF-8 BOM, or plain UTF-8) and resolves the tab name.
    /// Returns <see cref="DefaultTabName"/> on empty or undecodable bytes.
    /// </summary>
    public static string ReadFromBytes(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0)
        {
            return DefaultTabName;
        }

        try
        {
            string decoded;
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                decoded = StrictUtf16Le.GetString(bytes, 2, bytes.Length - 2);
            }
            else if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                decoded = StrictUtf16Be.GetString(bytes, 2, bytes.Length - 2);
            }
            else if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                decoded = StrictUtf8.GetString(bytes, 3, bytes.Length - 3);
            }
            else
            {
                decoded = StrictUtf8.GetString(bytes);
            }

            return Resolve(decoded);
        }
        catch (DecoderFallbackException)
        {
            return DefaultTabName;
        }
        catch (ArgumentException)
        {
            return DefaultTabName;
        }
    }

    /// <summary>
    /// Reads and resolves the tab name from disk, returning <see cref="DefaultTabName"/> if missing or unreadable.
    /// </summary>
    public static string ReadFromFile(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return DefaultTabName;
        }

        try
        {
            return ReadFromBytes(File.ReadAllBytes(filePath));
        }
        catch (Exception)
        {
            return DefaultTabName;
        }
    }
}
