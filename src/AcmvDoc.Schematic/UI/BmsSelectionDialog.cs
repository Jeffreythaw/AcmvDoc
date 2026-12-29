using System.Drawing;
using System.Windows.Forms;
using AcmvDoc.Dialogs;
using AcmvDoc.Core.Export;
using AcmvDoc.Core.Schematic;
using WinFormsColor = System.Drawing.Color;

namespace AcmvDoc.Schematic.UI;

/// <summary>
/// Modal BMS Schematic configuration dialog shown BEFORE any Revit Transaction.
/// - Select model control/data/communication circuits to include.
/// - Select equipment (AHU, FCU, pump, fan, chiller) and auto-export the BMS points CSV template.
/// - Load a user-filled BMS points CSV (AI / AO / DI / DO); never fabricates unlisted points.
/// </summary>
public sealed class BmsSelectionDialog : ScaledDialog
{
    private readonly IReadOnlyList<BmsControlCircuitSnapshot> _circuits;
    private readonly IReadOnlyList<BmsEquipmentItem> _equipment;
    private readonly CheckedListBox _circuitList;
    private readonly CheckedListBox _equipmentList;
    private readonly System.Windows.Forms.TextBox _csvPathBox;
    private readonly System.Windows.Forms.TextBox _viewNameBox;

    public IReadOnlyList<BmsControlCircuitSnapshot> SelectedCircuits { get; private set; } = Array.Empty<BmsControlCircuitSnapshot>();
    public IReadOnlyList<BmsEquipmentItem> SelectedEquipment { get; private set; } = Array.Empty<BmsEquipmentItem>();
    public string PointsCsvPath => _csvPathBox.Text.Trim();
    public string DraftingViewName => _viewNameBox.Text.Trim();

    public BmsSelectionDialog(
        IReadOnlyList<BmsControlCircuitSnapshot> circuits,
        IReadOnlyList<BmsEquipmentItem> equipment,
        string defaultExportDir,
        string defaultViewName = "ACMV_BMS_Schematic")
        : base("ACMV - Generate BMS Schematic", new Size(720, 640), new Size(440, 440))
    {
        ArgumentNullException.ThrowIfNull(circuits);
        ArgumentNullException.ThrowIfNull(equipment);
        _circuits = circuits;
        _equipment = equipment;

        _circuitList = Ui.CheckedList();
        foreach (var c in _circuits)
        {
            var ctrl = SchematicClassifier.NormalizeTagOrTbc(c.ControllerMark);
            var ckt = SchematicClassifier.NormalizeTagOrTbc(c.CircuitNumber);
            _circuitList.Items.Add($"[{c.SystemTypeName}] {ctrl} - Ckt {ckt} ({c.ConnectedDevices.Count} device(s))", isChecked: true);
        }

        _equipmentList = Ui.CheckedList();
        foreach (var eq in _equipment)
        {
            _equipmentList.Items.Add($"{eq.Mark} | {eq.FamilyAndType} ({eq.LevelName})", isChecked: true);
        }

        _csvPathBox = new System.Windows.Forms.TextBox();

        var btnExportTemplate = Ui.Button("Export BMS Points CSV Template...");
        btnExportTemplate.Click += (_, _) =>
        {
            var chosen = GetCheckedEquipment();
            if (chosen.Count == 0)
            {
                MessageBox.Show(this, "Select at least one equipment item before exporting the template.", "ACMV - BMS Template", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            using var sfd = new SaveFileDialog
            {
                Title = "Save BMS Points CSV Template",
                Filter = "CSV files (*.csv)|*.csv",
                InitialDirectory = ExportFolder.NearestExisting(defaultExportDir) ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                FileName = $"BMS_Points_Template_{DateTimeOffset.Now.ToOffset(TimeSpan.FromHours(8)):yyyyMMdd}.csv"
            };

            if (sfd.ShowDialog(this) == DialogResult.OK)
            {
                try
                {
                    BmsSchematicBuilder.WritePointsTemplateCsv(sfd.FileName, chosen);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    MessageBox.Show(this, $"Could not save the template:\n{ex.Message}", "ACMV - BMS Template", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                _csvPathBox.Text = sfd.FileName;
                MessageBox.Show(
                    this,
                    $"BMS Points CSV template saved to:\n{sfd.FileName}\n\nFill in PointType (AI / AO / DI / DO) and PointName rows, save the CSV, then click 'Run Pre-Check'.",
                    "ACMV - Template Exported",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
        };

        var btnBrowse = Ui.Button("Browse...");
        btnBrowse.Click += (_, _) =>
        {
            using var ofd = new OpenFileDialog
            {
                Title = "Select Filled BMS Points CSV",
                Filter = "CSV files (*.csv)|*.csv|All files (*.*)|*.*",
                InitialDirectory = ExportFolder.NearestExisting(defaultExportDir) ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            };

            if (ofd.ShowDialog(this) == DialogResult.OK)
                _csvPathBox.Text = ofd.FileName;
        };

        _viewNameBox = new System.Windows.Forms.TextBox { Text = defaultViewName };

        var btnOk = Ui.Button("Run Pre-Check");
        btnOk.Click += (_, _) =>
        {
            var pickedCircuits = new List<BmsControlCircuitSnapshot>();
            foreach (int idx in _circuitList.CheckedIndices)
                pickedCircuits.Add(_circuits[idx]);

            var pickedEq = GetCheckedEquipment();

            if (pickedCircuits.Count == 0 && string.IsNullOrWhiteSpace(_csvPathBox.Text))
            {
                MessageBox.Show(this, "Select at least one control/data circuit or provide a filled BMS points CSV.", "ACMV - BMS Input Required", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (string.IsNullOrWhiteSpace(_viewNameBox.Text))
            {
                MessageBox.Show(this, "Please enter a Drafting View name.", "ACMV - View Name Required", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            SelectedCircuits = pickedCircuits;
            SelectedEquipment = pickedEq;
            DialogResult = DialogResult.OK;
            Close();
        };

        var btnCancel = Ui.CancelButton();
        AcceptButton = btnOk;
        CancelButton = btnCancel;

        SetContent(
            Ui.Rows(
                (Ui.Text($"1. Model Control / Data / Communication Circuits ({_circuits.Count} found):"), 0),
                (_circuitList, 40),
                (Ui.Text($"2. Select Equipment for BMS Points CSV Template / Mapping ({_equipment.Count} found):"), 0),
                (_equipmentList, 60),
                (Ui.Line((btnExportTemplate, 0)), 0),
                (Ui.Text("3. Filled BMS Points CSV (optional if drawing model control/data circuits only):"), 0),
                (Ui.Line((_csvPathBox, 100), (btnBrowse, 0)), 0),
                (Ui.Text("Target Drafting View name (existing view updated in place, preserving user annotations):"), 0),
                (_viewNameBox, 0)),
            Ui.Footer([], [btnOk, btnCancel]));
    }

    private List<BmsEquipmentItem> GetCheckedEquipment()
    {
        var list = new List<BmsEquipmentItem>();
        foreach (int idx in _equipmentList.CheckedIndices)
            list.Add(_equipment[idx]);
        return list;
    }
}
