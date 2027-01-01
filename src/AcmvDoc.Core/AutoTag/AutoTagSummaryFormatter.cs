using System.Text;

namespace AcmvDoc.Core.AutoTag;

public enum AutoTagTextStatus
{
    Filled = 0,
    PartlyBlank = 1,
    Blank = 2
}

public sealed record AutoTagRunSummary(
    string ViewName,
    IReadOnlyDictionary<AutoTagCategory, int> AddedByCategory,
    IReadOnlyDictionary<AutoTagSkipReason, int> SkippedByReason,
    IReadOnlyDictionary<AutoTagCategory, int> BlankByCategory,
    int CheckPositionCount,
    int FailedCount,
    IReadOnlyList<string> Warnings,
    IReadOnlyDictionary<AutoTagCategory, int>? PartlyBlankByCategory = null)
{
    public int TotalAdded => AddedByCategory.Values.Sum();
    public int TotalBlank => BlankByCategory.Values.Sum();
    public int TotalPartlyBlank => PartlyBlankByCategory?.Values.Sum() ?? 0;
}

public static class AutoTagSummaryFormatter
{
    /// <summary>
    /// Classifies a tag's displayed text as wholly blank, partly blank (contains a '?' part alongside other text),
    /// or filled.
    /// </summary>
    public static AutoTagTextStatus ClassifyTagText(string? tagText)
    {
        if (IsBlankTagText(tagText))
            return AutoTagTextStatus.Blank;

        if (tagText!.Contains('?'))
            return AutoTagTextStatus.PartlyBlank;

        return AutoTagTextStatus.Filled;
    }

    /// <summary>
    /// Detects tags whose displayed text is empty or consists only of Revit's '?' placeholder characters.
    /// </summary>
    public static bool IsBlankTagText(string? tagText)
    {
        if (string.IsNullOrWhiteSpace(tagText))
            return true;

        var trimmed = tagText.Trim();
        var hasQuestionMark = false;
        foreach (var ch in trimmed)
        {
            if (ch == '?')
            {
                hasQuestionMark = true;
                continue;
            }

            if (char.IsWhiteSpace(ch) || ch is '/' or '-' or ':' or ',' or 'x' or '×' or '|' or '(' or ')')
                continue;

            return false;
        }

        return hasQuestionMark;
    }

    public static bool IsPartlyBlankTagText(string? tagText) =>
        ClassifyTagText(tagText) == AutoTagTextStatus.PartlyBlank;

    public static string Format(AutoTagRunSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);

        var sb = new StringBuilder();
        sb.AppendLine($"View: {summary.ViewName}");
        sb.AppendLine();

        if (summary.TotalAdded == 0)
        {
            sb.AppendLine("No new tags were added.");
        }
        else
        {
            sb.AppendLine($"Tags added: {summary.TotalAdded}");
            foreach (var info in AutoTagCatalog.All)
            {
                if (summary.AddedByCategory.TryGetValue(info.Category, out var count) && count > 0)
                    sb.AppendLine($"  - {info.DisplayName}: {count}");
            }
        }

        var alreadyTagged = summary.SkippedByReason.GetValueOrDefault(AutoTagSkipReason.AlreadyTagged);
        var tooShort = summary.SkippedByReason.GetValueOrDefault(AutoTagSkipReason.Short);
        var vertical = summary.SkippedByReason.GetValueOrDefault(AutoTagSkipReason.Vertical);
        var sameRun = summary.SkippedByReason.GetValueOrDefault(AutoTagSkipReason.SameRun);
        var totalSkipped = alreadyTagged + tooShort + vertical + sameRun;

        if (totalSkipped > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"Skipped: {totalSkipped}");
            if (alreadyTagged > 0) sb.AppendLine($"  - Already tagged in this view: {alreadyTagged}");
            if (tooShort > 0) sb.AppendLine($"  - Too short for a tag: {tooShort}");
            if (vertical > 0) sb.AppendLine($"  - Vertical or end-on in this view: {vertical}");
            if (sameRun > 0) sb.AppendLine($"  - Same duct/pipe run (already covered): {sameRun}");
        }

        if (summary.TotalBlank > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"Tags with blank text: {summary.TotalBlank} (kept on the drawing, not deleted):");
            foreach (var info in AutoTagCatalog.All)
            {
                if (summary.BlankByCategory.TryGetValue(info.Category, out var count) && count > 0)
                    sb.AppendLine($"  - {info.DisplayName}: {count} — likely empty: {info.BlankParameterHint}");
            }
        }

        if (summary.TotalPartlyBlank > 0 && summary.PartlyBlankByCategory is not null)
        {
            sb.AppendLine();
            sb.AppendLine($"Tags partly blank (contains '?'): {summary.TotalPartlyBlank} (kept on the drawing, not deleted):");
            foreach (var info in AutoTagCatalog.All)
            {
                if (summary.PartlyBlankByCategory.TryGetValue(info.Category, out var count) && count > 0)
                    sb.AppendLine($"  - {info.DisplayName}: {count} — check empty parameter: {info.BlankParameterHint}");
            }
        }

        if (summary.CheckPositionCount > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"Check position: {summary.CheckPositionCount} tag(s) had no completely free space nearby and were placed at the least crowded spot.");
        }

        if (summary.FailedCount > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"Could not tag: {summary.FailedCount} element(s). See command-log.txt for details.");
        }

        if (summary.Warnings.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Notes:");
            foreach (var w in summary.Warnings.Take(10))
                sb.AppendLine($"  - {w}");
        }

        if (summary.TotalAdded > 0)
        {
            sb.AppendLine();
            sb.AppendLine("New tags are selected. Press Ctrl+Z to undo.");
        }

        return sb.ToString().TrimEnd();
    }
}
