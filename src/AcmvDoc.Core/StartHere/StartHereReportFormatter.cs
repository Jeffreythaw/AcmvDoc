using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AcmvDoc.Core.AutoTag;

namespace AcmvDoc.Core.StartHere;

/// <summary>
/// Pure formatter and path sanitizer for the Start Here diagnostic report.
/// Leaves out Windows user name, full project paths, and project address; replaces
/// user profile paths with %USERPROFILE%. Nothing is sent anywhere.
/// </summary>
public static class StartHereReportFormatter
{
    public const int MaxCommandLogLines = 200;

    public const string PrivacyNotice =
        "This report stays on your computer; nothing is sent anywhere. "
        + "It leaves out your Windows user name, full project paths, and project address, "
        + "but includes view and linked model names.";

    private static readonly Regex WindowsUserProfileRegex = new(
        @"[A-Za-z]:\\Users\\[^\\/\r\n""'<>|]+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex UnixUserProfileRegex = new(
        @"/Users/[^/\r\n""'<>|]+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string BuildFileName(DateTimeOffset timestamp) =>
        $"ACMV_Report_{timestamp.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture)}.txt";

    /// <summary>
    /// Chooses the first writable directory in priority order:
    /// Desktop -> Documents -> %AppData%\AcmvDoc.
    /// </summary>
    public static string ResolveReportDirectory(
        string? desktopDir,
        string? documentsDir,
        string appDataAcmvDocDir,
        Func<string, bool>? canWriteDirectory = null)
    {
        var probe = canWriteDirectory ?? DefaultCanWriteDirectory;
        foreach (var candidate in new[] { desktopDir, documentsDir, appDataAcmvDocDir })
        {
            if (string.IsNullOrWhiteSpace(candidate))
                continue;
            if (probe(candidate))
                return candidate;
        }

        return appDataAcmvDocDir;
    }

    public static IReadOnlyList<string> ReadLastLines(string filePath, int maxLines = MaxCommandLogLines)
    {
        if (string.IsNullOrWhiteSpace(filePath) || maxLines <= 0 || !File.Exists(filePath))
            return Array.Empty<string>();

        try
        {
            var queue = new Queue<string>(Math.Min(maxLines + 1, 256));
            foreach (var line in File.ReadLines(filePath))
            {
                if (queue.Count == maxLines)
                    queue.Dequeue();
                queue.Enqueue(line);
            }
            return queue.ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [$"Could not read command log: {ex.Message}"];
        }
    }

    /// <summary>
    /// Replaces the active user's profile directory and any C:\Users\&lt;name&gt; or /Users/&lt;name&gt; prefix
    /// with %USERPROFILE%, and strips any supplied full project path down to the file name only.
    /// </summary>
    public static string SanitizeText(
        string? text,
        string? userProfilePath = null,
        string? projectFullPath = null)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        var result = text;

        if (!string.IsNullOrWhiteSpace(projectFullPath))
        {
            var full = projectFullPath.Trim();
            var lastSep = full.LastIndexOfAny(['\\', '/']);
            var dir = lastSep > 0 ? full[..lastSep] : string.Empty;
            var fileName = lastSep >= 0 && lastSep + 1 < full.Length ? full[(lastSep + 1)..] : full;
            result = ReplaceCaseInsensitive(result, full, string.IsNullOrWhiteSpace(fileName) ? "<project>" : fileName);
            var forwardFull = full.Replace('\\', '/');
            if (!string.Equals(forwardFull, full, StringComparison.Ordinal))
                result = ReplaceCaseInsensitive(result, forwardFull, string.IsNullOrWhiteSpace(fileName) ? "<project>" : fileName);
            if (!string.IsNullOrWhiteSpace(dir) && dir.Length > 3)
            {
                result = ReplaceCaseInsensitive(result, dir, "<project-folder>");
                var forwardDir = dir.Replace('\\', '/');
                if (!string.Equals(forwardDir, dir, StringComparison.Ordinal))
                    result = ReplaceCaseInsensitive(result, forwardDir, "<project-folder>");
            }
        }

        if (!string.IsNullOrWhiteSpace(userProfilePath))
        {
            var trimmed = userProfilePath.Trim().TrimEnd('\\', '/');
            if (trimmed.Length > 0)
            {
                result = ReplaceCaseInsensitive(result, trimmed, "%USERPROFILE%");
                var forward = trimmed.Replace('\\', '/');
                if (!string.Equals(forward, trimmed, StringComparison.Ordinal))
                    result = ReplaceCaseInsensitive(result, forward, "%USERPROFILE%");
            }
        }

        result = WindowsUserProfileRegex.Replace(result, "%USERPROFILE%");
        result = UnixUserProfileRegex.Replace(result, "%USERPROFILE%");
        return result;
    }

    public static string FormatReport(
        StartHereSnapshot snapshot,
        IReadOnlyList<StartHereToolRow> rows,
        string? userProfilePath = null,
        string? projectFullPath = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(rows);

        string Clean(string? value) => SanitizeText(value, userProfilePath, projectFullPath);

        var sb = new StringBuilder();
        sb.AppendLine("ACMV DOC - START HERE DIAGNOSTIC REPORT");
        sb.AppendLine($"Generated: {snapshot.CapturedAt.ToString("dd MMM yyyy HH:mm:ss zzz", CultureInfo.InvariantCulture)}");
        sb.AppendLine($"Privacy: {PrivacyNotice}");
        sb.AppendLine();

        // 1. Add-ins & DLL paths
        sb.AppendLine("=== ADD-INS ===");
        foreach (var addIn in snapshot.AddIns)
        {
            if (addIn.IsInstalled)
            {
                var path = string.IsNullOrWhiteSpace(addIn.DllPath) ? "(path unavailable)" : Clean(addIn.DllPath);
                sb.AppendLine($"- {addIn.ComponentName} ({addIn.AssemblyName}): v{addIn.Version} | {path}");
            }
            else
            {
                sb.AppendLine($"- {addIn.ComponentName} ({addIn.AssemblyName}): Not installed");
            }
        }
        sb.AppendLine();

        // 2. Revit version & build
        sb.AppendLine("=== REVIT ===");
        sb.AppendLine($"Version: {snapshot.RevitVersionName} ({snapshot.RevitVersionNumber})");
        sb.AppendLine($"Build: {snapshot.RevitVersionBuild}");
        sb.AppendLine($"Open document: {(string.IsNullOrWhiteSpace(snapshot.ProjectTitle) ? "(unnamed)" : Clean(snapshot.ProjectTitle))} ({(snapshot.IsFamilyDocument ? "Family" : "Project")})");
        sb.AppendLine($"Config valid: {(snapshot.ConfigValid ? "Yes" : "No")}");
        if (!snapshot.ConfigValid && snapshot.ConfigErrors.Count > 0)
        {
            foreach (var err in snapshot.ConfigErrors)
                sb.AppendLine($"  Config error: {Clean(err)}");
        }
        sb.AppendLine();

        // 3. Active view
        sb.AppendLine("=== ACTIVE VIEW ===");
        if (snapshot.ActiveView is null)
        {
            sb.AppendLine("Active view: (none)");
        }
        else
        {
            var v = snapshot.ActiveView;
            sb.AppendLine($"Name: {v.Name}");
            sb.AppendLine($"Type: {v.ViewType}{(v.IsTemplate ? " (Template)" : string.Empty)}");
            sb.AppendLine($"Scale: {(v.Scale > 0 ? $"1:{v.Scale}" : "N/A")}");
            sb.AppendLine($"Crop active: {(v.CropBoxActive ? "Yes" : "No")}");
            sb.AppendLine($"Phase: {(string.IsNullOrWhiteSpace(v.PhaseName) ? "(none)" : v.PhaseName)}");
        }
        sb.AppendLine();

        // 4. Readiness rows
        sb.AppendLine("=== TOOL READINESS ===");
        foreach (var row in rows)
        {
            sb.AppendLine($"- {row.ToolName} [{row.StatusLabel}]");
            sb.AppendLine($"  Changes/Creates: {row.WhatItChanges}");
            sb.AppendLine($"  Status detail: {Clean(row.Detail)}");
        }
        sb.AppendLine();

        // 5. Sheets & systems
        sb.AppendLine("=== SHEETS AND SYSTEMS ===");
        sb.AppendLine($"Printable sheets: {snapshot.PrintableSheetCount} (placeholder sheets: {snapshot.PlaceholderSheetCount})");
        sb.AppendLine($"Floor plans: {snapshot.FloorPlanCount} | View Template target views: {snapshot.TemplateTargetViewCount} | Template '{snapshot.ViewTemplateName}': {(snapshot.ViewTemplateExists ? "Exists" : "Not created yet")}");
        sb.AppendLine($"Open model systems: {snapshot.HostCounts.TotalSystems} total ({snapshot.HostCounts.MechanicalSystemCount} Mechanical/Duct, {snapshot.HostCounts.PipingSystemCount} Piping)");
        if (snapshot.LinkCounts.Count > 0)
        {
            var linkSysTotal = snapshot.LinkCounts.Where(l => l.IsLoaded).Sum(l => l.TotalSystems);
            sb.AppendLine($"Loaded linked model systems: {linkSysTotal} total");
        }
        sb.AppendLine();

        // 6. Per-category counts (Host + each link)
        sb.AppendLine("=== CATEGORY COUNTS (WHOLE MODEL / ACTIVE VIEW / UNTAGGED IN VIEW) ===");
        AppendModelCounts(sb, snapshot.HostCounts);
        if (snapshot.LinkCounts.Count == 0)
        {
            sb.AppendLine("Revit links: none");
        }
        else
        {
            foreach (var link in snapshot.LinkCounts)
                AppendModelCounts(sb, link);
        }

        if (snapshot.NestedLinkNames.Count > 0)
            sb.AppendLine($"Nested links (not tagged/checked): {string.Join(", ", snapshot.NestedLinkNames)}");
        sb.AppendLine();

        // 7. Loaded tag families
        sb.AppendLine("=== LOADED TAG FAMILIES ===");
        foreach (var info in AutoTagCatalog.All)
        {
            var specific = snapshot.LoadedTags.SpecificTagsByCategory.TryGetValue(info.Category, out var list)
                ? list
                : Array.Empty<string>();
            var label = specific.Count > 0
                ? $"{specific.Count} ({string.Join("; ", specific.Take(10))}{(specific.Count > 10 ? "; ..." : string.Empty)})"
                : "None";
            sb.AppendLine($"- {info.DisplayName}: {label}");
        }

        var multi = snapshot.LoadedTags.MultiCategoryTags;
        sb.AppendLine($"- Multi-Category tags: {(multi.Count > 0 ? $"{multi.Count} ({string.Join("; ", multi.Take(10))}{(multi.Count > 10 ? "; ..." : string.Empty)})" : "None")}");
        sb.AppendLine();

        if (snapshot.ScanWarnings.Count > 0)
        {
            sb.AppendLine("=== SCAN NOTES ===");
            foreach (var w in snapshot.ScanWarnings)
                sb.AppendLine($"- {Clean(w)}");
            sb.AppendLine();
        }

        // 8. Last 200 lines of command-log.txt
        sb.AppendLine($"=== COMMAND LOG (LAST {MaxCommandLogLines} LINES) ===");
        if (snapshot.RecentCommandLogLines.Count == 0)
        {
            sb.AppendLine("(no command-log.txt entries found)");
        }
        else
        {
            foreach (var line in snapshot.RecentCommandLogLines.TakeLast(MaxCommandLogLines))
                sb.AppendLine(Clean(line));
        }

        return sb.ToString();
    }

    private static void AppendModelCounts(StringBuilder sb, StartHereModelCounts m)
    {
        var header = m.IsHost
            ? $"Open model ({m.ModelName}):"
            : $"Link '{m.ModelName}' [{m.LinkStatus}{(m.IsNested ? ", Nested" : string.Empty)}]:";
        sb.AppendLine(header);

        if (!m.IsLoaded)
        {
            sb.AppendLine("  (unloaded; element counts unavailable)");
            return;
        }

        foreach (var info in AutoTagCatalog.All)
        {
            var whole = m.WholeModelByCategory.GetValueOrDefault(info.Category);
            var inView = m.ActiveViewByCategory.GetValueOrDefault(info.Category);
            var untagged = m.ActiveViewUntaggedByCategory.GetValueOrDefault(info.Category);
            sb.AppendLine($"  - {info.DisplayName}: {whole} model / {inView} in view / {untagged} untagged");
        }

        sb.AppendLine($"  - Clash target elements (structure/arch/other MEP): {m.TargetCategoryElementCount}");
        sb.AppendLine($"  - Systems: {m.MechanicalSystemCount} Mechanical/Duct, {m.PipingSystemCount} Piping");
    }

    private static string ReplaceCaseInsensitive(string input, string search, string replacement) =>
        input.Replace(search, replacement, StringComparison.OrdinalIgnoreCase);

    private static bool DefaultCanWriteDirectory(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            var probe = Path.Combine(path, $".acmv-write-test-{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
