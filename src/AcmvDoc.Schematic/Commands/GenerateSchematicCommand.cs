using System.Reflection;
using System.Windows.Forms;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using AcmvDoc.Commands;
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
    protected override string Title => "ACMV - Schematic";

    protected override Result Run(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var uiDoc = commandData.Application.ActiveUIDocument;
        if (uiDoc is null)
        {
            message = "Open a Revit project before generating a schematic.";
            return Result.Cancelled;
        }

        var doc = uiDoc.Document;
        var assemblyDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        var loadResult = UserConfigStorage.LoadActiveConfig(assemblyDir, out var configPath);
        if (!loadResult.IsValid || loadResult.Config is null)
        {
            RevitTaskDialog.Show(
                "ACMV - Invalid Config",
                $"Configuration errors in {configPath}:\n\n- {string.Join("\n- ", loadResult.Errors)}");
            return Result.Failed;
        }

        var config = loadResult.Config;

        // 1. Collect all PipingSystem and MechanicalSystem instances BEFORE any Transaction
        var systemOptions = MepModelExtractor.ListMepSystems(doc);
        if (systemOptions.Count == 0)
        {
            RevitTaskDialog.Show(
                "ACMV - No MEP Systems Found",
                "No PipingSystem or MechanicalSystem elements were found in the active model. No changes were made.");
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

        // 3. Extract snapshots, build unified pipe+duct graph, and run Pre-Check BEFORE any Transaction
        var (snapshots, descriptors) = MepModelExtractor.ExtractSnapshots(doc, selectedSystems, includeUnknownDiagnostics);
        var graph = SchematicGraphBuilder.Build(
            snapshots,
            descriptors,
            config,
            new SchematicGraphOptions(groupRepeatedTerminals));

        var preCheck = SchematicModelChecker.CheckMepNetwork(snapshots, graph, config);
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
            title,
            "ACMV - MEP Schematic Generated",
            graph,
            preCheck,
            drawAnyway,
            coordinationDisclaimer: null,
            checkCsvPath,
            diagCsvPath,
            exportDir.Note,
            ref message);
    }
}
