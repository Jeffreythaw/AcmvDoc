using System.Drawing;
using System.Windows.Forms;
using AcmvDoc.Dialogs;
using Autodesk.Revit.DB;
using AcmvDoc.Schematic.Services;
using WinFormsColor = System.Drawing.Color;

namespace AcmvDoc.Schematic.UI;

/// <summary>
/// Modal Electrical SLD panel selection dialog shown BEFORE any Revit Transaction.
/// </summary>
public sealed class ElectricalSelectionDialog : ScaledDialog
{
    private readonly IReadOnlyList<ElectricalPanelOption> _options;
    private readonly CheckedListBox _listBox;
    private readonly System.Windows.Forms.TextBox _viewNameBox;

    public IReadOnlyList<ElementId> SelectedPanelIds { get; private set; } = Array.Empty<ElementId>();
    public string DraftingViewName => _viewNameBox.Text.Trim();

    public ElectricalSelectionDialog(
        IReadOnlyList<ElectricalPanelOption> options,
        string defaultViewName = "ACMV_Electrical_SLD")
        : base("ACMV - Generate Electrical SLD", new Size(620, 500), new Size(400, 280))
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;

        _listBox = Ui.CheckedList();
        foreach (var opt in _options)
            _listBox.Items.Add(opt.DisplayLabel, isChecked: true);

        var pickButtons = Ui.Line(
            (Ui.Button("Select All", () => Ui.SetAll(_listBox, _ => true)), 0),
            (Ui.Button("Clear", () => Ui.SetAll(_listBox, _ => false)), 0));

        _viewNameBox = new System.Windows.Forms.TextBox { Text = defaultViewName };

        var btnOk = Ui.Button("Run Pre-Check");
        btnOk.Click += (_, _) =>
        {
            var picked = new List<ElementId>();
            foreach (int idx in _listBox.CheckedIndices)
                picked.Add(_options[idx].PanelId);

            if (picked.Count == 0)
            {
                MessageBox.Show(this, "Please select at least one panel.", "ACMV - Selection Required", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (string.IsNullOrWhiteSpace(_viewNameBox.Text))
            {
                MessageBox.Show(this, "Please enter a Drafting View name.", "ACMV - View Name Required", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            SelectedPanelIds = picked;
            DialogResult = DialogResult.OK;
            Close();
        };

        var btnCancel = Ui.CancelButton();
        AcceptButton = btnOk;
        CancelButton = btnCancel;

        SetContent(
            Ui.Rows(
                (Ui.Text("Select electrical switchboards / panels (MSB, SMSB, DB) to build the Single-Line Diagram:"), 0),
                (_listBox, 100),
                (pickButtons, 0),
                (Ui.Text("Target Drafting View name (existing view updated in place, preserving user annotations):"), 0),
                (_viewNameBox, 0)),
            Ui.Footer([], [btnOk, btnCancel]));
    }
}
