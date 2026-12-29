using System.Text;
using System.Windows.Forms;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Nice3point.Revit.Extensions;
using AcmvDoc.Commands;
using AcmvDoc.Dialogs;
using AcmvDoc.Core.Models;
using AcmvDoc.Core.Schematic;
using AcmvDoc.Schematic.Services;
using AcmvDoc.Schematic.UI;
using RevitTaskDialog = Autodesk.Revit.UI.TaskDialog;

namespace AcmvDoc.Schematic.Commands;

/// <summary>
/// Shared orchestration helper for MEP Schematic, Electrical SLD, and BMS Schematic commands:
/// pre-check dialog with click-to-select/zoom & CSV export, single-engine Drafting View render,
/// post-draw equipment/terminal count verification, and summary reporting.
/// </summary>
internal static class SchematicCommandHelper
{
    public static void SelectAndZoomElement(UIDocument uiDoc, long elementIdValue)
    {
        if (elementIdValue <= 0)
            return;

        try
        {
            var id = new ElementId(elementIdValue);
            var elem = id.ToElementOrDefault<Element>(uiDoc.Document);
            if (elem is null)
                return;

            uiDoc.Selection.SetElementIds([id]);
            uiDoc.ShowElements(id);
        }
        catch (Exception)
        {
            // Non-fatal if Revit cannot zoom in current active view (e.g. schedule or sheet)
        }
    }

    public static (bool Proceed, bool DrawAnywayWithErrors, string CheckCsvPath) RunPreCheckFlow(
        UIDocument uiDoc,
        SchematicPreCheckReport report,
        string checkTitle,
        string exportDir,
        string csvPrefix)
    {
        var stamp = DateTimeOffset.Now.ToOffset(TimeSpan.FromHours(8)).ToString("yyyyMMdd_HHmmss");
        var defaultCsvPath = Path.Combine(exportDir, $"{csvPrefix}_PreCheck_{stamp}.csv");

        using var dialog = new PreCheckDialog(
            report,
            checkTitle,
            exportDir,
            elemId => SelectAndZoomElement(uiDoc, elemId));

        if (dialog.ShowDialog() != DialogResult.OK || !dialog.ProceedDraw)
        {
            return (false, false, dialog.ExportedCsvPath ?? string.Empty);
        }

        // Persist the pre-check CSV automatically so the check report is always auditable
        var csvPath = !string.IsNullOrWhiteSpace(dialog.ExportedCsvPath)
            ? dialog.ExportedCsvPath!
            : defaultCsvPath;

        if (string.IsNullOrWhiteSpace(dialog.ExportedCsvPath))
            SchematicModelChecker.WriteCheckCsv(csvPath, report);

        return (true, dialog.DrawAnywayWithErrors, csvPath);
    }

    public static Result RenderVerifyAndShowSummary(
        UIDocument uiDoc,
        AcmvDocConfig config,
        string configPath,
        string targetViewName,
        string schematicType,
        string title,
        string dialogCaption,
        MepSchematicGraph graph,
        SchematicPreCheckReport preCheck,
        bool drawAnywayWithErrors,
        string? coordinationDisclaimer,
        string checkCsvPath,
        string? diagnosticsCsvPath,
        string exportFolderNote,
        ref string message)
    {
        if (graph.IsEmpty)
        {
            RevitTaskDialog.Show(
                dialogCaption,
                "Nothing to draw for the selected items. No changes were made.");
            return Result.Cancelled;
        }

        var layoutOpts = new SchematicLayoutOptions(
            MarkIncomplete: drawAnywayWithErrors && preCheck.HasErrors,
            BrokenElementIds: drawAnywayWithErrors ? preCheck.GetErrorElementIds() : null,
            CoordinationDisclaimer: coordinationDisclaimer);

        var layout = SchematicLayoutEngine.ComputeLayout(graph, config, title, layoutOpts);

        CommandLog.Write($"{schematicType}: drawing {layout.Lines.Count} lines and {layout.Texts.Count} texts");
        SchematicRenderReport? renderReport;
        using (var busy = new BusyWindow(dialogCaption))
        {
            busy.Say($"Drawing {graph.Nodes.Count} symbols and {graph.Edges.Count} connections. A large selection can take a few minutes...");
            renderReport = SchematicDraftingViewRenderer.Render(uiDoc.Document, targetViewName, layout, schematicType);
        }

        if (renderReport is null)
        {
            message = "Nothing was drawn. The existing view was kept.";
            return Result.Cancelled;
        }
        if (renderReport.ViewId == ElementId.InvalidElementId)
        {
            message = $"Failed to create or update Drafting View '{targetViewName}': {string.Join("; ", renderReport.Warnings)}";
            return Result.Failed;
        }

        // Post-draw verification: verify graph equipment/terminal count matches drawn count (including grouped items)
        var postCheck = SchematicModelChecker.VerifyPostDrawCounts(graph, layout, renderReport.RenderedNodeIds, renderReport.CreatedTextNotes);

        var draftingView = renderReport.ViewId.ToElementOrDefault<ViewDrafting>(uiDoc.Document);
        if (draftingView is not null)
        {
            try
            {
                uiDoc.ActiveView = draftingView;
            }
            catch (Exception ex)
            {
                CommandLog.Write($"{schematicType}: could not switch to the new view. {ex.Message}");
            }
        }

        var summary = new StringBuilder();
        summary.AppendLine($"Project Browser > Drafting Views > {renderReport.ViewName} ({(renderReport.ViewCreated ? "Created" : "Updated in place")})");
        summary.AppendLine($"Bands: {graph.Levels.Count} | Nodes: {graph.Nodes.Count} | Connections: {graph.Edges.Count}");
        summary.AppendLine($"Replaced managed elements: {renderReport.DeletedManagedElements} (your separate notes and lines are kept; dimensions attached to generated lines are removed)");
        summary.AppendLine($"Created elements: {renderReport.CreatedDetailLines} lines, {renderReport.CreatedDetailArcs} arcs, {renderReport.CreatedFilledRegions} filled regions, {renderReport.CreatedTextNotes} text notes");
        summary.AppendLine($"Pre-check: {preCheck.ErrorCount} Error(s), {preCheck.WarningCount} Warning(s)"
            + (drawAnywayWithErrors ? " [Drawn with INCOMPLETE markers]" : string.Empty));
        summary.AppendLine($"Post-draw count check: {postCheck.Summary}");

        if (!string.IsNullOrWhiteSpace(coordinationDisclaimer))
            summary.AppendLine($"Required note: {coordinationDisclaimer}");

        summary.AppendLine($"Config: {configPath}");
        if (exportFolderNote.Length > 0)
            summary.AppendLine(exportFolderNote);
        if (!string.IsNullOrWhiteSpace(checkCsvPath))
            summary.AppendLine($"Pre-Check CSV: {checkCsvPath}");
        if (!string.IsNullOrWhiteSpace(diagnosticsCsvPath))
            summary.AppendLine($"Diagnostics CSV: {diagnosticsCsvPath}");

        summary.AppendLine();
        summary.AppendLine("Place this Drafting View on a Sheet to export with PDF + DWG Pack.");

        if (!postCheck.IsMatch)
        {
            summary.AppendLine();
            summary.AppendLine("WARNING: Review missing geometry or annotations before issuing.");
        }

        if (renderReport.Warnings.Count > 0)
        {
            summary.AppendLine();
            summary.AppendLine("Render Warnings:");
            foreach (var w in renderReport.Warnings.Take(8))
                summary.AppendLine($"- {w}");
        }

        RevitTaskDialog.Show(dialogCaption, summary.ToString());
        return Result.Succeeded;
    }
}
