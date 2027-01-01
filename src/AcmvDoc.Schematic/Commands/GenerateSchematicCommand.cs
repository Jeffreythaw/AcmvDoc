using System.Reflection;
using System.Windows.Forms;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Nice3point.Revit.Extensions;
using AcmvDoc.Commands;
using AcmvDoc.Dialogs;
using AcmvDoc.Core.Config;
using AcmvDoc.Core.Export;
using AcmvDoc.Core.Schematic;
using AcmvDoc.Schematic.Services;
using AcmvDoc.Schematic.UI;
using RevitTaskDialog = Autodesk.Revit.UI.TaskDialog;

namespace AcmvDoc.Schematic.Commands;

[Transaction(TransactionMode.Manual)]
public sealed class GenerateSchematicCommand : SafeCommand
{
    private static readonly BuiltInCategory[] LinkMepCategories =
    [
        BuiltInCategory.OST_DuctCurves,
        BuiltInCategory.OST_FlexDuctCurves,
        BuiltInCategory.OST_PipeCurves,
        BuiltInCategory.OST_FlexPipeCurves
    ];

    protected override string Title => "ACMV - Schematic";

    protected override Result Run(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var uiDoc = commandData.Application.ActiveUIDocument;
        if (uiDoc is null)
        {
            message = "Open a Revit project before generating a schematic. No changes were made.";
            return Result.Cancelled;
        }

        var doc = uiDoc.Document;
        if (doc.IsFamilyDocument)
        {
            message = "MEP Schematic works on Revit project (.rvt) files, not family files. No changes were made.";
            return Result.Cancelled;
        }

        var assemblyDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        var loadResult = UserConfigStorage.LoadActiveConfig(assemblyDir, out var configPath);
        if (!loadResult.IsValid || loadResult.Config is null)
        {
            CommandLog.Write($"{Title}: invalid config at '{configPath}' ({loadResult.Errors.Count} error(s))");
            RevitTaskDialog.Show(
                "ACMV - Invalid Config",
                $"No schematic was generated. Fix the configuration errors in {configPath}:\n\n- {string.Join("\n- ", loadResult.Errors)}");
            return Result.Failed;
        }

        var config = loadResult.Config;

        // 1. Collect all PipingSystem and MechanicalSystem instances BEFORE any Transaction
        var systemOptions = MepModelExtractor.ListMepSystems(doc);
        CommandLog.Write($"{Title}: found {systemOptions.Count} MEP system(s) in open model");

        if (systemOptions.Count == 0)
        {
            var linksWithMep = FindLoadedLinksWithDuctsOrPipes(doc);
            message = linksWithMep.Count > 0
                ? $"This model has no pipe or duct systems, so no Drafting View was created.\n\nDucts or pipes were found in linked model(s): {string.Join(", ", linksWithMep)}.\nOpen that .rvt file directly to run MEP Schematic."
                : "This model has no pipe or duct systems, so there is nothing to draw and no Drafting View was created.\n\nIf the pipes and ducts are in a linked model, open that .rvt file itself and run the command there.";
            return Result.Cancelled;
        }

        // 2. Ask the user to select systems BEFORE any Transaction begins
        IReadOnlyList<MepSystemOption> selectedSystems;
        string targetViewName;
        bool groupRepeatedTerminals;
        bool includeUnknownDiagnostics;

        var defaultGroupTerminals = config.Schematic?.GroupRepeatedTerminalsByDefault ?? true;
        using (var dialog = new SystemSelectionDialog(systemOptions, defaultGroupTerminals))
        {
            if (dialog.ShowDialog() != DialogResult.OK || dialog.SelectedSystems.Count == 0)
                return Result.Cancelled;

            selectedSystems = dialog.SelectedSystems;
            targetViewName = dialog.DraftingViewName;
            groupRepeatedTerminals = dialog.GroupRepeatedTerminals;
            includeUnknownDiagnostics = dialog.IncludeUnknownSystemDiagnostics;
        }

        CommandLog.Write($"{Title}: {selectedSystems.Count} of {systemOptions.Count} systems selected, targetView='{targetViewName}'");
        using var busy = new BusyWindow(Title);
        busy.Say("Reading the selected systems from the model...");

        // 3. Extract snapshots, build unified pipe+duct graph, and run Pre-Check BEFORE any Transaction
        var (snapshots, descriptors) = MepModelExtractor.ExtractSnapshots(doc, selectedSystems, includeUnknownDiagnostics);
        var graph = SchematicGraphBuilder.Build(
            snapshots,
            descriptors,
            config,
            new SchematicGraphOptions(groupRepeatedTerminals));

        var preCheck = SchematicModelChecker.CheckMepNetwork(snapshots, graph, config);
        CommandLog.Write($"{Title}: {snapshots.Count} elements read, {graph.Nodes.Count} symbols, {graph.Edges.Count} edges, {preCheck.ErrorCount} errors, {preCheck.WarningCount} warnings");
        busy.Hide();

        var exportDir = ExportFolder.Resolve(doc.PathName, config.Output.OutputRootSubfolder);

        // 4. Show Pre-Check window (blocks drawing on Errors unless user clicks "Draw anyway")
        var (proceed, drawAnyway, checkCsvPath) = SchematicCommandHelper.RunPreCheckFlow(
            uiDoc,
            preCheck,
            "MEP Schematic",
            exportDir.FolderPath,
            "MEP_Schematic");

        if (!proceed)
            return Result.Cancelled;

        // 5. Write Diagnostics CSV (unconnected connectors & unknown-system ElementIds)
        var stamp = DateTimeOffset.Now.ToOffset(TimeSpan.FromHours(8)).ToString("yyyyMMdd_HHmmss");
        var diagCsvPath = Path.Combine(exportDir.FolderPath, $"Schematic_Diagnostics_{stamp}.csv");
        SchematicDiagnosticWriter.WriteDiagnosticsCsv(diagCsvPath, graph.Diagnostics);

        var selectedNames = selectedSystems.Select(s => s.Descriptor.SystemName).ToList();
        var titleSummary = selectedNames.Count <= 4
            ? string.Join(", ", selectedNames)
            : $"{string.Join(", ", selectedNames.Take(4))} (+{selectedNames.Count - 4} more)";
        var title = $"MEP SCHEMATIC ({titleSummary})";

        // 6. Render, run post-draw count verification, and show summary
        return SchematicCommandHelper.RenderVerifyAndShowSummary(
            uiDoc,
            config,
            configPath,
            targetViewName,
            "MEP",
            title,
            "ACMV - MEP Schematic Generated",
            graph,
            preCheck,
            drawAnyway,
            checkCsvPath,
            diagCsvPath,
            exportDir.Note,
            snapshots.Count,
            ref message);
    }

    private static List<string> FindLoadedLinksWithDuctsOrPipes(Document doc)
    {
        var names = new List<string>();
        try
        {
            var links = doc.CollectElements()
                .OfClass<RevitLinkInstance>()
                .ToElements()
                .OfType<RevitLinkInstance>();

            foreach (var link in links)
            {
                var linkDoc = link.GetLinkDocument();
                if (linkDoc is null)
                    continue;

                if (linkDoc.CollectElements().OfCategories(LinkMepCategories).Instances().Any())
                {
                    var title = string.IsNullOrWhiteSpace(linkDoc.Title) ? link.Name : linkDoc.Title.Trim();
                    if (!names.Contains(title, StringComparer.OrdinalIgnoreCase))
                        names.Add(title);
                }
            }
        }
        catch (Exception ex)
        {
            CommandLog.Write($"ACMV - Schematic: could not inspect linked models: {ex.Message}");
        }

        return names;
    }
}
