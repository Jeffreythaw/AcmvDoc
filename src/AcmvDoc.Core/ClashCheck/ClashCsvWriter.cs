using System.Globalization;
using System.Text;

namespace AcmvDoc.Core.ClashCheck;

/// <summary>
/// Writes clash check CSV reports with:
/// - Coverage summary &amp; Not Checked breakdown at the top (never saying "0 clash" when incomplete)
/// - Explicit model-vs-site limitation notice
/// - Excel formula injection protection (leading '=', '+', '-', '@', Tab, CR prefixed with apostrophe)
/// - Grouped clashes, separated duplicates, and full Not Checked register.
/// </summary>
public static class ClashCsvWriter
{
    private static readonly TimeSpan SingaporeOffset = TimeSpan.FromHours(8);

    public static string BuildCsv(ClashCheckReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var sb = new StringBuilder();
        var sgt = report.GeneratedAtUtc.ToOffset(SingaporeOffset);

        // Top coverage summary section
        sb.AppendLine("Section,Metric,Value");
        WriteRow(sb, "Summary", "Generated (SGT)", sgt.ToString("dd MMM yyyy HH:mm:ss 'SGT'", CultureInfo.InvariantCulture));
        WriteRow(sb, "Summary", "Scope", $"{report.Options.Scope} ({report.Options.ScopeDescription})");
        WriteRow(sb, "Summary", "Clearance Setting (mm)", report.Options.ClearanceMm.ToString("0.#", CultureInfo.InvariantCulture));
        WriteRow(sb, "Summary", "Coverage Headline", report.Coverage.Headline);
        WriteRow(sb, "Summary", "Side A other services", report.ExcludedSideACount.ToString(CultureInfo.InvariantCulture));
        WriteRow(sb, "Summary", "Total Elements In Scope", report.Coverage.TotalElementsInScope.ToString(CultureInfo.InvariantCulture));
        WriteRow(sb, "Summary", "Cleared by bounds only", report.BoundsOnlyCount.ToString(CultureInfo.InvariantCulture));
        WriteRow(sb, "Summary", "Checked Elements", report.Coverage.CheckedElementsCount.ToString(CultureInfo.InvariantCulture));
        WriteRow(sb, "Summary", "Not Checked Elements", report.Coverage.NotCheckedElementsCount.ToString(CultureInfo.InvariantCulture));
        WriteRow(sb, "Summary", "Unloaded Links", report.Coverage.UnloadedLinkCount.ToString(CultureInfo.InvariantCulture));
        WriteRow(sb, "Summary", "Closed Worksets", report.Coverage.ClosedWorksetCount.ToString(CultureInfo.InvariantCulture));
        WriteRow(sb, "Summary", "Cancelled Mid-Run", report.Coverage.WasCancelled ? "Yes" : "No");
        WriteRow(sb, "Summary", "Not Checked Reasons", ClashCoverageFormatter.FormatReasonBreakdown(report.Coverage.NotCheckedByReason));
        WriteRow(sb, "Summary", "Confirmed Clashes", report.Coverage.ConfirmedCount.ToString(CultureInfo.InvariantCulture));
        WriteRow(sb, "Summary", "Clearance Issues", report.Coverage.ClearanceCount.ToString(CultureInfo.InvariantCulture));
        WriteRow(sb, "Summary", "Uncertain Issues", report.Coverage.UncertainCount.ToString(CultureInfo.InvariantCulture));
        WriteRow(sb, "Summary", "Duplicates (Separated)", report.Coverage.DuplicateCount.ToString(CultureInfo.InvariantCulture));
        WriteRow(sb, "Summary", "Model vs Site Limitation", ClashCategoryCatalog.ModelLimitationNotice);

        WriteRow(sb, "Summary", "Exclusions", ClashCategoryCatalog.ExclusionNotice);

        foreach (var w in report.PreCheck.Warnings)
            WriteRow(sb, "PreCheckWarning", w.Code, $"[{w.ModelName}] {w.Details}");

        foreach (var a in report.PreCheck.LinkAlignments)
            WriteRow(sb, "LinkAlignment", a.LinkName, $"{a.Status} | {a.Details}");

        sb.AppendLine();

        // Main clashes table
        sb.AppendLine("GroupId,ResultKind,Status,Level,Grid,ElementA_Id,ElementA_Link,ElementA_Category,ElementA_Size,ElementB_Id,ElementB_Link,ElementB_Category,ElementB_Size,PenetrationMm,GapMm,RequiredClearanceMm,ShortfallMm,AssumedInsulation,GenericModel,MisalignedLink,BoxOnly,UpdatedBy,UpdatedAtSgt,StatusReason,Notes,ClashKey");

        foreach (var f in report.Findings)
        {
            var updatedSgt = f.UpdatedAtUtc.HasValue
                ? f.UpdatedAtUtc.Value.ToOffset(SingaporeOffset).ToString("dd MMM yyyy HH:mm 'SGT'", CultureInfo.InvariantCulture)
                : string.Empty;

            WriteRow(sb,
                f.GroupId,
                f.ResultKind.ToString(),
                f.Status.ToString(),
                f.LevelName,
                f.GridLocation,
                f.ElementA.ElementId.ToString(CultureInfo.InvariantCulture),
                f.ElementA.ModelDisplayName,
                f.ElementA.CategoryDisplayName,
                f.ElementA.SizeDisplay,
                f.ElementB.ElementId.ToString(CultureInfo.InvariantCulture),
                f.ElementB.ModelDisplayName,
                f.ElementB.CategoryDisplayName,
                f.ElementB.SizeDisplay,
                f.PenetrationMm.ToString("0.0", CultureInfo.InvariantCulture),
                f.SurfaceGapMm.ToString("0.0", CultureInfo.InvariantCulture),
                f.RequiredClearanceMm.ToString("0.0", CultureInfo.InvariantCulture),
                f.ClearanceShortfallMm.ToString("0.0", CultureInfo.InvariantCulture),
                f.IsAssumedInsulation ? "Assumed" : "Modeled/NA",
                f.IsGenericModelInvolved ? "Yes (Uncertain Category)" : "No",
                f.IsFromMisalignedLink ? "Yes" : "No",
                f.IsBoxOnly ? "Yes" : "No",
                f.UpdatedBy,
                updatedSgt,
                f.StatusReason,
                f.Notes,
                f.ClashKey);
        }

        sb.AppendLine();

        // Separated duplicates table
        sb.AppendLine("DuplicateKey,Level,Grid,Category,Size,ElementA_Id,ElementA_Link,ElementB_Id,ElementB_Link,CenterOffsetMm,Details");
        foreach (var d in report.Duplicates)
        {
            WriteRow(sb,
                d.DuplicateKey,
                d.LevelName,
                d.GridLocation,
                d.CategoryDisplayName,
                d.SizeDisplay,
                d.ElementA.ElementId.ToString(CultureInfo.InvariantCulture),
                d.ElementA.ModelDisplayName,
                d.ElementB.ElementId.ToString(CultureInfo.InvariantCulture),
                d.ElementB.ModelDisplayName,
                d.CenterOffsetMm.ToString("0.0", CultureInfo.InvariantCulture),
                d.Details);
        }

        sb.AppendLine();

        // Not checked items table
        sb.AppendLine("NotCheckedReason,ModelName,ElementId,UniqueId,Category,Details");
        foreach (var nc in report.NotCheckedItems)
        {
            WriteRow(sb,
                ClashCoverageFormatter.FormatReasonName(nc.Reason),
                nc.ModelName,
                nc.ElementId.ToString(CultureInfo.InvariantCulture),
                nc.UniqueId,
                nc.Category,
                nc.Details);
        }

        return sb.ToString();
    }

    public static void WriteCsv(string filePath, ClashCheckReport report)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(report);

        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        using var stream = new FileStream(filePath, FileMode.Create, FileAccess.Write);
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        writer.Write(BuildCsv(report));
    }

    /// <summary>
    /// Escapes a CSV cell per RFC 4180 and neutralizes Excel/Calc formula injection
    /// (leading '=', '+', '-', '@', Tab, or CR characters are prefixed with a single quote).
    /// </summary>
    public static string EscapeFormulaSafeCsv(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        var safe = value;
        var firstChar = safe[0];
        if (firstChar is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            // Keep clean single dash placeholder or pure negative numbers safe?
            // Even safer for Excel formula injection: neutralize '-', '+', '=', '@', '\t', '\r'
            // unless it is a plain "-" placeholder or pure finite number.
            var isPureNumber = firstChar == '-'
                && safe.Length > 1
                && double.TryParse(safe, NumberStyles.Float, CultureInfo.InvariantCulture, out _);

            if (!isPureNumber && safe != "-")
                safe = "'" + safe;
        }
        else
        {
            // Also guard leading spaces followed by formula prefix (e.g. " =CMD|...")
            var trimmedStart = safe.TrimStart(' ');
            if (trimmedStart.Length > 0 && trimmedStart[0] is '=' or '+' or '@' or '\t' or '\r')
                safe = "'" + safe;
        }

        var needsQuotes = safe.IndexOfAny([',', '"', '\r', '\n']) >= 0;
        if (!needsQuotes)
            return safe;

        return $"\"{safe.Replace("\"", "\"\"")}\"";
    }

    private static void WriteRow(StringBuilder sb, params string[] fields)
    {
        for (var i = 0; i < fields.Length; i++)
        {
            if (i > 0)
                sb.Append(',');
            sb.Append(EscapeFormulaSafeCsv(fields[i]));
        }
        sb.AppendLine();
    }
}
