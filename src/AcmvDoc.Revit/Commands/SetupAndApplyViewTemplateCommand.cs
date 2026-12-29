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
            message = "Open a Revit project before running Setup & Apply View Template.";
            return Result.Cancelled;
        }

        var loadResult = ConfigPathResolver.LoadActiveConfig(out var configPath);
        if (!loadResult.IsValid || loadResult.Config is null)
        {
            TaskDialog.Show(
                "ACMV - Invalid Config",
                $"Configuration errors in {configPath}:\n\n- {string.Join("\n- ", loadResult.Errors)}");
            return Result.Failed;
        }

        var config = loadResult.Config;
        var targetViews = SheetTargetResolver.ResolveTargetViewsForTemplate(
            uiDoc,
            config.ViewTemplate.ApplyToFloorAndCeilingPlansWhenNoSelection, out var all);

        if (targetViews.Count == 0)
        {
            TaskDialog.Show(
                "ACMV - No Target Views",
                "No Floor Plans, Ceiling Plans, or Sheets with placed views were found to apply the template.");
            return Result.Cancelled;
        }

        if (all && !SheetTargetResolver.ConfirmAll($"Apply the template to all {targetViews.Count} plan views?"))
            return Result.Cancelled;

        var service = new ViewTemplateService();
        var report = service.SetupAndApply(uiDoc.Document, config, targetViews);

        if (report.ViewsUpdated == 0)
        {
            message = "No target views were updated. " + string.Join(" ", report.Warnings.Take(3));
            return Result.Failed;
        }

        var summary = new StringBuilder();
        summary.AppendLine($"View Template: {report.TemplateName} ({(report.TemplateCreated ? "Created" : "Updated")})");
        summary.AppendLine($"Vector-safe mode: DisplayStyle={config.ViewTemplate.DisplayStyle}, Shadows/DepthCueing/SketchyLines=OFF");
        summary.AppendLine($"ACMV Filters configured: {report.FiltersConfigured}");
        summary.AppendLine($"Non-ACMV MEP categories muted (Halftone): {report.NonAcmvCategoriesMuted}");
        summary.AppendLine($"Views updated with template: {report.ViewsUpdated}");
        summary.AppendLine($"Revit Link overrides applied (Halftone): {report.LinkInstancesToned}");
        summary.AppendLine($"Config file: {configPath}");

        if (report.Warnings.Count > 0)
        {
            summary.AppendLine();
            summary.AppendLine("Warnings:");
            foreach (var warning in report.Warnings.Take(10))
                summary.AppendLine($"- {warning}");
        }

        TaskDialog.Show("ACMV - View Template Applied", summary.ToString());
        return Result.Succeeded;
    }
}
