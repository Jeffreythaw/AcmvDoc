using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using AcmvDoc.Commands;
using AcmvDoc.Revit.Services;

namespace AcmvDoc.Revit.Commands;

[Transaction(TransactionMode.Manual)]
public sealed class SetupAndApplyViewTemplateCommand : SafeCommand
{
    protected override string Title => "ACMV - View Template";

    protected override Result Run(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var uiDoc = commandData.Application.ActiveUIDocument;
        if (uiDoc is null)
        {
            message = "Open a Revit project before running Setup & Apply View Template. No changes were made.";
            return Result.Cancelled;
        }

        if (uiDoc.Document.IsFamilyDocument)
        {
            message = "Setup & Apply View Template works on Revit project (.rvt) files, not family files. No changes were made.";
            return Result.Cancelled;
        }

        var loadResult = ConfigPathResolver.LoadActiveConfig(out var configPath);
        if (!loadResult.IsValid || loadResult.Config is null)
        {
            CommandLog.Write($"{Title}: invalid config at '{configPath}' ({loadResult.Errors.Count} error(s))");
            TaskDialog.Show(
                "ACMV - Invalid Config",
                $"No changes were made. Fix the configuration errors in {configPath}:\n\n- {string.Join("\n- ", loadResult.Errors)}");
            return Result.Failed;
        }

        var config = loadResult.Config;
        var targetViews = SheetTargetResolver.ResolveTargetViewsForTemplate(
            uiDoc,
            config.ViewTemplate.ApplyToFloorAndCeilingPlansWhenNoSelection, out var all);

        CommandLog.Write($"{Title}: resolved targetViews={targetViews.Count}, allPlans={all}");

        if (targetViews.Count == 0)
        {
            message = "No Floor Plans, Ceiling Plans, Sections, Elevations, or Sheets with placed views were found to apply the template. Open or select a plan view and try again. No changes were made.";
            return Result.Cancelled;
        }

        var template = config.ViewTemplate;
        var replacements = 0;
        var scaleChanges = 0;
        var affected = 0;
        foreach (var view in targetViews)
        {
            var replace = view.ViewTemplateId != ElementId.InvalidElementId &&
                !string.Equals(uiDoc.Document.GetElement(view.ViewTemplateId)?.Name,
                    template.TemplateName, StringComparison.OrdinalIgnoreCase);
            var rescale = template.DefaultScale > 0 && view.Scale != template.DefaultScale;
            if (replace) replacements++;
            if (rescale) scaleChanges++;
            if (replace || rescale) affected++;
        }

        if (all || affected > 0)
        {
            var scope = all ? $"all {targetViews.Count} plan views" : $"{targetViews.Count} target view(s)";
            var question = $"Apply {template.TemplateName} to {scope}?";
            if (affected > 0)
                question += $"\n{affected} view(s) have different settings.";
            if (replacements > 0)
                question += $"\nReplace the existing template on {replacements} view(s).";
            if (scaleChanges > 0)
                question += $"\nChange the scale to 1:{template.DefaultScale} on {scaleChanges} view(s).";
            if (!SheetTargetResolver.ConfirmAll(question))
                return Result.Cancelled;
        }

        var service = new ViewTemplateService();
        var report = service.SetupAndApply(uiDoc.Document, config, targetViews);

        CommandLog.Write(
            $"{Title}: template='{report.TemplateName}', created={report.TemplateCreated}, viewsUpdated={report.ViewsUpdated}/{targetViews.Count}, "
            + $"filtersConfigured={report.FiltersConfigured}, matchedFilters={report.MatchedFilterCount}, "
            + $"ductPipesInViews={report.TotalDuctPipeElementsInTargetViews}, matchedHost={report.MatchedHostElements}, "
            + $"matchedLinked={report.MatchedLinkedElements}, linksToned={report.LinkInstancesToned}, warnings={report.Warnings.Count}");

        if (report.ViewsUpdated == 0)
        {
            var reason = report.Warnings.Count > 0
                ? string.Join("\n- ", report.Warnings.Take(5))
                : "No target views accepted the view template.";
            TaskDialog.Show(
                Title,
                $"No views were updated and no changes were saved.\n\nReason:\n- {reason}");
            return Result.Failed;
        }

        var viewList = report.UpdatedViewNames.Count <= 5
            ? string.Join(", ", report.UpdatedViewNames)
            : $"{string.Join(", ", report.UpdatedViewNames.Take(5))} (+{report.UpdatedViewNames.Count - 5} more)";

        var noFilterMatches = report.TotalMatchedElements == 0;
        var mainInstruction = noFilterMatches
            ? (report.TotalDuctPipeElementsInTargetViews == 0
                ? "View template applied, but no ducts or pipes are visible in the target view(s)."
                : "View template applied, but no ACMV filter matched any duct or pipe system in the target view(s).")
            : "View template applied.";

        var summary = new StringBuilder();
        summary.AppendLine($"View Template: {report.TemplateName} ({(report.TemplateCreated ? "Created" : "Updated")})");
        summary.AppendLine($"Where to look: Properties > Identity Data > View Template = {report.TemplateName}");
        summary.AppendLine($"Views updated ({report.ViewsUpdated}): {viewList}");
        summary.AppendLine($"Vector-safe mode: DisplayStyle={config.ViewTemplate.DisplayStyle}, Shadows/DepthCueing/SketchyLines=OFF");
        summary.AppendLine($"ACMV filters configured: {report.FiltersConfigured} (matched: {report.MatchedFilterCount})");

        if (noFilterMatches)
        {
            summary.AppendLine();
            if (report.TotalDuctPipeElementsInTargetViews == 0)
            {
                summary.AppendLine("Why colours did not change: 0 host or linked ducts/pipes are visible in the target view(s). Check Visibility/Graphics, view range, or whether linked MEP models are loaded.");
            }
            else
            {
                summary.AppendLine($"Why colours did not change: {report.TotalDuctPipeElementsInTargetViews} duct/pipe element(s) were visible in the target view(s), but 0 matched the ACMV filter rules in acmv-doc-config.json.");
                if (report.SampleUnmatchedSystems.Count > 0)
                    summary.AppendLine($"Systems seen in target view(s): {string.Join("; ", report.SampleUnmatchedSystems)}");
                summary.AppendLine("Use Open Config Folder to check MatchMode and MatchTokens in acmv-doc-config.json.");
            }
        }
        else
        {
            summary.AppendLine($"Duct/pipe elements matched by ACMV filters: {report.TotalMatchedElements} of {report.TotalDuctPipeElementsInTargetViews} ({report.MatchedHostElements} open model, {report.MatchedLinkedElements} linked)");
            var matchedList = report.FilterMatchCounts
                .Where(kv => kv.Value > 0)
                .OrderByDescending(kv => kv.Value)
                .Take(6)
                .Select(kv => $"{kv.Key}: {kv.Value}");
            summary.AppendLine($"Matched filters: {string.Join(", ", matchedList)}");
        }

        summary.AppendLine($"Non-ACMV MEP categories muted (Halftone): {report.NonAcmvCategoriesMuted}");
        summary.AppendLine($"Revit Link overrides applied (Halftone): {report.LinkInstancesToned}");
        summary.AppendLine($"Config file: {configPath}");

        if (report.Warnings.Count > 0)
        {
            summary.AppendLine();
            summary.AppendLine("Warnings:");
            foreach (var warning in report.Warnings.Take(10))
                summary.AppendLine($"- {warning}");
        }

        using var dialog = new TaskDialog(Title)
        {
            MainInstruction = mainInstruction,
            MainContent = summary.ToString(),
            CommonButtons = TaskDialogCommonButtons.Close
        };
        dialog.Show();
        return Result.Succeeded;
    }
}
