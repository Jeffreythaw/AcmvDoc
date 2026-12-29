using System.Reflection;
using System.Windows.Forms;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using AcmvDoc.Core.Config;
using AcmvDoc.Core.Schematic;
using AcmvDoc.Schematic.Services;
using AcmvDoc.Schematic.UI;
using RevitTaskDialog = Autodesk.Revit.UI.TaskDialog;

namespace AcmvDoc.Schematic.Commands;

[Transaction(TransactionMode.Manual)]
public sealed class GenerateElectricalSldCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var uiDoc = commandData.Application.ActiveUIDocument;
        if (uiDoc is null)
        {
            message = "Open a Revit project before generating an Electrical SLD.";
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

        // 1. List power panels BEFORE any Transaction
        var panelOptions = ElectricalModelExtractor.ListPowerPanels(doc);
        if (panelOptions.Count == 0)
        {
            RevitTaskDialog.Show(
                "ACMV - No Electrical Panels Found",
                "No electrical switchboards or panels were found in the active model. No changes were made.");
            return Result.Cancelled;
        }

        IReadOnlyList<ElementId> selectedPanelIds;
        string targetViewName;
        using (var dialog = new ElectricalSelectionDialog(panelOptions))
        {
            if (dialog.ShowDialog() != DialogResult.OK || dialog.SelectedPanelIds.Count == 0)
                return Result.Cancelled;

            selectedPanelIds = dialog.SelectedPanelIds;
            targetViewName = dialog.DraftingViewName;
        }

        // 2. Extract model panels & circuits strictly from Revit parameters (never calculate/guess ratings or cable sizes)
        var (panels, circuits) = ElectricalModelExtractor.Extract(doc, selectedPanelIds);
        var build = ElectricalSldBuilder.Build(panels, circuits);

        var exportDir = SchematicCommandHelper.ResolveExportDirectory(doc, config.Output.OutputRootSubfolder);
        var (proceed, drawAnyway, checkCsvPath) = SchematicCommandHelper.RunPreCheckFlow(
            uiDoc,
            build.PreCheck,
            "Electrical SLD",
            exportDir,
            "Electrical_SLD");

        if (!proceed)
            return Result.Cancelled;

        return SchematicCommandHelper.RenderVerifyAndShowSummary(
            uiDoc,
            config,
            configPath,
            targetViewName,
            "ELECTRICAL SINGLE-LINE DIAGRAM (SLD)",
            "ACMV - Electrical SLD Generated",
            build.Graph,
            build.PreCheck,
            drawAnyway,
            coordinationDisclaimer: SchematicClassifier.CoordinationDisclaimerText,
            checkCsvPath,
            diagnosticsCsvPath: null,
            ref message);
    }
}
