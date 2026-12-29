using System.Globalization;
using System.Text;
using AcmvDoc.Core.ClashCheck;

namespace AcmvDoc.Core.ModelCheck;

/// <summary>
/// Writes ACMV Model Check CSV reports with:
/// - Overall coverage &amp; per-rule coverage summary FIRST (never saying "no issues" when incomplete)
/// - Explicit report-only and exclusion notices (demolished &amp; non-primary design options skipped)
/// - Excel/Calc formula-injection protection on every cell via ClashCsvWriter.EscapeFormulaSafeCsv
/// - Findings table, Rule+Type groups table, and Not Checked register.
/// </summary>
public static class ModelCheckCsvWriter
{
    private static readonly TimeSpan SingaporeOffset = TimeSpan.FromHours(8);

    public static string BuildCsv(ModelCheckReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var sb = new StringBuilder();
        var sgt = report.GeneratedAtUtc.ToOffset(SingaporeOffset);
        var cov = report.Coverage;

        // 1. Overall Coverage Summary first
        sb.AppendLine("Section,Metric,Value");
        WriteRow(sb, "Summary", "Generated (SGT)", sgt.ToString("dd MMM yyyy HH:mm:ss 'SGT'", CultureInfo.InvariantCulture));
        WriteRow(sb, "Summary", "Scope", $"{report.Options.Scope} ({report.Options.ScopeDescription})");
        WriteRow(sb, "Summary", "Coverage Headline", cov.Headline);
        WriteRow(sb, "Summary", "Full Coverage", cov.IsFullCoverage ? "Yes" : "No");
        WriteRow(sb, "Summary", "Total ACMV Elements In Scope", cov.TotalElementsInScope.ToString(CultureInfo.InvariantCulture));
        WriteRow(sb, "Summary", "Rules Enabled", cov.EnabledRulesCount.ToString(CultureInfo.InvariantCulture));
        WriteRow(sb, "Summary", "Rules Fully Checked", cov.CheckedRulesCount.ToString(CultureInfo.InvariantCulture));
        WriteRow(sb, "Summary", "Rules Partial or Not Checked", cov.PartialOrNotCheckedRulesCount.ToString(CultureInfo.InvariantCulture));
        WriteRow(sb, "Summary", "Errors", cov.ErrorCount.ToString(CultureInfo.InvariantCulture));
        WriteRow(sb, "Summary", "Warnings", cov.WarningCount.ToString(CultureInfo.InvariantCulture));
        WriteRow(sb, "Summary", "Uncertain", cov.UncertainCount.ToString(CultureInfo.InvariantCulture));
        WriteRow(sb, "Summary", "Not Checked Records", cov.NotCheckedItemCount.ToString(CultureInfo.InvariantCulture));
        WriteRow(sb, "Summary", "Unloaded Links", cov.UnloadedLinkCount.ToString(CultureInfo.InvariantCulture));
        WriteRow(sb, "Summary", "Closed Worksets", cov.ClosedWorksetCount.ToString(CultureInfo.InvariantCulture));
        WriteRow(sb, "Summary", "Skipped Demolished Elements", cov.SkippedDemolishedCount.ToString(CultureInfo.InvariantCulture));
        WriteRow(sb, "Summary", "Skipped Non-Primary Design Option Elements", cov.SkippedNonPrimaryDesignOptionCount.ToString(CultureInfo.InvariantCulture));
        WriteRow(sb, "Summary", "Cancelled Mid-Run", cov.WasCancelled ? "Yes" : "No");
        WriteRow(sb, "Summary", "Not Checked Reasons", ModelCheckCoverageFormatter.FormatReasonBreakdown(cov.NotCheckedByReason));
        WriteRow(sb, "Summary", "Exclusions", ModelCheckCoverageFormatter.FormatExclusionNotice(cov.SkippedDemolishedCount, cov.SkippedNonPrimaryDesignOptionCount));
        WriteRow(sb, "Summary", "Report-Only Guarantee", ModelCheckRuleCatalog.ReportOnlyNotice);

        sb.AppendLine();

        // 2. Per-Rule Coverage Table
        sb.AppendLine("RuleId,RuleName,Enabled,CoverageStatus,ElementsInScope,ElementsChecked,ElementsNotChecked,Errors,Warnings,Uncertain,Reasons");
        foreach (var rc in cov.RuleCoverages)
        {
            WriteRow(sb,
                rc.RuleCode,
                rc.RuleName,
                rc.Enabled ? "Yes" : "No",
                rc.Status.ToString(),
                rc.ElementsInScope.ToString(CultureInfo.InvariantCulture),
                rc.ElementsChecked.ToString(CultureInfo.InvariantCulture),
                rc.ElementsNotChecked.ToString(CultureInfo.InvariantCulture),
                rc.ErrorCount.ToString(CultureInfo.InvariantCulture),
                rc.WarningCount.ToString(CultureInfo.InvariantCulture),
                rc.UncertainCount.ToString(CultureInfo.InvariantCulture),
                string.Join(" | ", rc.Reasons));
        }

        sb.AppendLine();

        // 3. Findings Table
        sb.AppendLine("GroupId,RuleId,Severity,Status,Model,ElementId,SecondaryElementId,Category,FamilyAndType,Level,Grid,IssueCode,MeasuredValue,Message,UpdatedBy,UpdatedAtSgt,StatusReason,FindingKey");
        foreach (var f in report.Findings)
        {
            var updatedSgt = f.UpdatedAtUtc.HasValue
                ? f.UpdatedAtUtc.Value.ToOffset(SingaporeOffset).ToString("dd MMM yyyy HH:mm 'SGT'", CultureInfo.InvariantCulture)
                : string.Empty;

            WriteRow(sb,
                f.GroupId,
                f.RuleId.ToString(),
                f.Severity.ToString(),
                f.Status.ToString(),
                f.ModelDisplayName,
                f.ElementId.ToString(CultureInfo.InvariantCulture),
                f.SecondaryElementId.HasValue ? f.SecondaryElementId.Value.ToString(CultureInfo.InvariantCulture) : string.Empty,
                f.CategoryDisplayName,
                f.FamilyAndType,
                f.LevelName,
                f.GridLocation,
                f.IssueCode,
                f.MeasuredValue,
                f.Message,
                f.UpdatedBy,
                updatedSgt,
                f.StatusReason,
                f.FindingKey);
        }

        sb.AppendLine();

        // 4. Grouped Summary (Same Rule + Same Type)
        sb.AppendLine("GroupId,RuleId,Category,FamilyAndType,WorstSeverity,FindingCount");
        foreach (var g in report.Groups)
        {
            WriteRow(sb,
                g.GroupId,
                g.RuleId.ToString(),
                g.CategoryDisplayName,
                g.FamilyAndType,
                g.WorstSeverity.ToString(),
                g.Count.ToString(CultureInfo.InvariantCulture));
        }

        sb.AppendLine();

        // 5. Not Checked Register
        sb.AppendLine("NotCheckedReason,RuleId,ModelName,ElementId,UniqueId,Category,Details");
        foreach (var nc in report.NotCheckedItems)
        {
            WriteRow(sb,
                ModelCheckCoverageFormatter.FormatReasonName(nc.Reason),
                nc.RuleId?.ToString() ?? "Scope",
                nc.ModelName,
                nc.ElementId > 0 ? nc.ElementId.ToString(CultureInfo.InvariantCulture) : string.Empty,
                nc.UniqueId,
                nc.Category,
                nc.Details);
        }

        return sb.ToString();
    }

    public static void WriteCsv(string filePath, ModelCheckReport report)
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

    private static void WriteRow(StringBuilder sb, params string[] fields)
    {
        for (var i = 0; i < fields.Length; i++)
        {
            if (i > 0)
                sb.Append(',');
            sb.Append(ClashCsvWriter.EscapeFormulaSafeCsv(fields[i]));
        }
        sb.AppendLine();
    }
}
