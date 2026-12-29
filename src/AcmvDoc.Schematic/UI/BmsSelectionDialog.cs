using System.Drawing;
using System.Windows.Forms;
using AcmvDoc.Core.Schematic;
using WinFormsColor = System.Drawing.Color;

namespace AcmvDoc.Schematic.UI;

/// <summary>
/// Modal BMS Schematic configuration dialog shown BEFORE any Revit Transaction.
/// - Select model control/data/communication circuits to include.
/// - Select equipment (AHU, FCU, pump, fan, chiller) and auto-export the BMS points CSV template.
/// - Load a user-filled BMS points CSV (AI / AO / DI / DO); never fabricates unlisted points.
/// </summary>
public sealed class BmsSelectionDialog : System.Windows.Forms.Form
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
    {
        ArgumentNullException.ThrowIfNull(circuits);
        ArgumentNullException.ThrowIfNull(equipment);
        _circuits = circuits;
        _equipment = equipment;

        Text = "ACMV - Generate BMS Schematic";
        Width = 640;
        Height = 560;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.0f);
        BackColor = WinFormsColor.White;

        var lblCircuits = new Label
        {
            Text = $"1. Model Control / Data / Communication Circuits ({_circuits.Count} found):",
            Left = 16,
            Top = 12,
            Width = 592,
            Height = 20
        };

        _circuitList = new CheckedListBox
        {
            Left = 16,
            Top = 34,
            Width = 592,
            Height = 110,
            CheckOnClick = true
        };
        foreach (var c in _circuits)
        {
            var ctrl = SchematicClassifier.NormalizeTagOrTbc(c.ControllerMark);
            var ckt = SchematicClassifier.NormalizeTagOrTbc(c.CircuitNumber);
            _circuitList.Items.Add($"[{c.SystemTypeName}] {ctrl} - Ckt {ckt} ({c.ConnectedDevices.Count} device(s))", isChecked: true);
        }

        var lblEq = new Label
        {
            Text = $"2. Select Equipment for BMS Points CSV Template / Mapping ({_equipment.Count} found):",
            Left = 16,
            Top = 152,
            Width = 592,
            Height = 20
        };

        _equipmentList = new CheckedListBox
        {
            Left = 16,
            Top = 174,
            Width = 592,
            Height = 148,
            CheckOnClick = true
        };
        foreach (var eq in _equipment)
        {
            _equipmentList.Items.Add($"{eq.Mark} | {eq.FamilyAndType} ({eq.LevelName})", isChecked: true);
        }

        _csvPathBox = new System.Windows.Forms.TextBox
        {
            Left = 16,
            Top = 390,
            Width = 496
        };

        var btnExportTemplate = new Button
        {
            Text = "Export BMS Points CSV Template...",
            Left = 16,
            Top = 330,
            Width = 230,
            Height = 28
        };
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
                InitialDirectory = Directory.Exists(defaultExportDir) ? defaultExportDir : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                FileName = $"BMS_Points_Template_{DateTimeOffset.Now.ToOffset(TimeSpan.FromHours(8)):yyyyMMdd}.csv"
            };

            if (sfd.ShowDialog(this) == DialogResult.OK)
            {
                BmsSchematicBuilder.WritePointsTemplateCsv(sfd.FileName, chosen);
                _csvPathBox.Text = sfd.FileName;
                MessageBox.Show(
                    this,
                    $"BMS Points CSV template saved to:\n{sfd.FileName}\n\nFill in PointType (AI / AO / DI / DO) and PointName rows, save the CSV, then click 'Run Pre-Check'.",
                    "ACMV - Template Exported",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
        };

        var lblCsv = new Label
        {
            Text = "3. Filled BMS Points CSV (optional if drawing model control/data circuits only):",
            Left = 16,
            Top = 368,
            Width = 592,
            Height = 20
        };

        var btnBrowse = new Button
        {
            Text = "Browse...",
            Left = 520,
            Top = 388,
            Width = 88,
            Height = 26
        };
        btnBrowse.Click += (_, _) =>
        {
            using var ofd = new OpenFileDialog
            {
                Title = "Select Filled BMS Points CSV",
                Filter = "CSV files (*.csv)|*.csv|All files (*.*)|*.*",
                InitialDirectory = Directory.Exists(defaultExportDir) ? defaultExportDir : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            };

            if (ofd.ShowDialog(this) == DialogResult.OK)
                _csvPathBox.Text = ofd.FileName;
        };

        var lblView = new Label
        {
            Text = "Target Drafting View name (existing view updated in place, preserving user annotations):",
            Left = 16,
            Top = 426,
            Width = 592,
            Height = 20
        };

        _viewNameBox = new System.Windows.Forms.TextBox
        {
            Left = 16,
            Top = 448,
            Width = 592,
            Text = defaultViewName
        };

        var btnOk = new Button { Text = "Run Pre-Check", Left = 376, Top = 484, Width = 136, Height = 30 };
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

        var btnCancel = new Button { Text = "Cancel", Left = 520, Top = 484, Width = 88, Height = 30, DialogResult = DialogResult.Cancel };

        AcceptButton = btnOk;
        CancelButton = btnCancel;
        Controls.AddRange([lblCircuits, _circuitList, lblEq, _equipmentList, btnExportTemplate, lblCsv, _csvPathBox, btnBrowse, lblView, _viewNameBox, btnOk, btnCancel]);
    }

    private List<BmsEquipmentItem> GetCheckedEquipment()
    {
        var list = new List<BmsEquipmentItem>();
        foreach (int idx in _equipmentList.CheckedIndices)
            list.Add(_equipment[idx]);
        return list;
    }
}
