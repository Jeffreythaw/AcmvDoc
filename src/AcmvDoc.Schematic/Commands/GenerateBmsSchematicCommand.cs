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
public sealed class GenerateBmsSchematicCommand : SafeCommand
{
    protected override string Title => "ACMV - BMS Schematic";

    protected override Result Run(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var uiDoc = commandData.Application.ActiveUIDocument;
        if (uiDoc is null)
        {
            message = "Open a Revit project before generating a BMS schematic.";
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
        var exportDir = ExportFolder.Resolve(doc.PathName, config.Output.OutputRootSubfolder);

        // 1. Collect model control/data/comm circuits AND selectable equipment BEFORE any Transaction
        var circuits = BmsModelExtractor.ListControlAndDataCircuits(doc);
        var equipment = BmsModelExtractor.ListControllableEquipment(doc);

        if (circuits.Count == 0 && equipment.Count == 0)
        {
            RevitTaskDialog.Show(
                "ACMV - No BMS Circuits or Equipment Found",
                "This model has no control or data circuits and no mechanical or plumbing equipment, so there is nothing to draw.\n\nIf they are in a linked model, open that .rvt file itself and run the command there.");
            return Result.Cancelled;
        }

        IReadOnlyList<BmsControlCircuitSnapshot> selectedCircuits;
        IReadOnlyList<BmsEquipmentItem> selectedEquipment;
        string csvPath;
        string targetViewName;

        using (var dialog = new BmsSelectionDialog(circuits, equipment, exportDir.FolderPath))
        {
            if (dialog.ShowDialog() != DialogResult.OK)
                return Result.Cancelled;

            selectedCircuits = dialog.SelectedCircuits;
            selectedEquipment = dialog.SelectedEquipment;
            csvPath = dialog.PointsCsvPath;
            targetViewName = dialog.DraftingViewName;
        }

        // 2. Parse user-supplied BMS points CSV strictly (never fabricate points not in CSV)
        BmsCsvParseResult? parsedCsv = null;
        if (!string.IsNullOrWhiteSpace(csvPath))
        {
            if (!File.Exists(csvPath))
            {
                parsedCsv = new BmsCsvParseResult(
                    Array.Empty<BmsPointRow>(),
                    [
                        new SchematicCheckFinding(
                            SchematicCheckSeverity.Error,
                            SchematicCheckCode.InvalidBmsCsv,
                            0,
                            "BMS CSV",
                            string.Empty,
                            SchematicClassifier.TbcText,
                            string.Empty,
                            BmsSchematicBuilder.BmsPointsSystemKey,
                            $"BMS points CSV file not found: {csvPath}")
                    ]);
            }
            else
            {
                parsedCsv = BmsSchematicBuilder.ParsePointsCsv(File.ReadAllText(csvPath));
            }
        }

        var build = BmsSchematicBuilder.Build(selectedCircuits, selectedEquipment, parsedCsv, config);

        // 3. Run Pre-Check window BEFORE any Transaction
        var (proceed, drawAnyway, checkCsvPath) = SchematicCommandHelper.RunPreCheckFlow(
            uiDoc,
            build.PreCheck,
            "BMS Schematic",
            exportDir.FolderPath,
            "BMS_Schematic");

        if (!proceed)
            return Result.Cancelled;

        return SchematicCommandHelper.RenderVerifyAndShowSummary(
            uiDoc,
            config,
            configPath,
            targetViewName,
            "BMS",
            "BMS CONTROL & POINTS SCHEMATIC",
            "ACMV - BMS Schematic Generated",
            build.Graph,
            build.PreCheck,
            drawAnyway,
            coordinationDisclaimer: SchematicClassifier.CoordinationDisclaimerText,
            checkCsvPath,
            diagnosticsCsvPath: null,
            exportDir.Note,
            ref message);
    }
}
