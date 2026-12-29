using System.Drawing;
using System.Windows.Forms;
using AcmvDoc.Dialogs;
using AcmvDoc.Core.Schematic;
using AcmvDoc.Schematic.Services;
using WinFormsColor = System.Drawing.Color;

namespace AcmvDoc.Schematic.UI;

/// <summary>
/// Modal MEP system-picker dialog shown BEFORE starting any Revit Transaction.
/// Lists all PipingSystem and MechanicalSystem definitions read dynamically from the model.
/// Cancelling or closing returns DialogResult.Cancel and makes zero model changes.
/// </summary>
public sealed class SystemSelectionDialog : ScaledDialog
{
    private readonly IReadOnlyList<MepSystemOption> _options;
    private readonly CheckedListBox _listBox;
    private readonly System.Windows.Forms.TextBox _viewNameBox;
    private readonly System.Windows.Forms.CheckBox _groupTerminalsCheckBox;
    private readonly System.Windows.Forms.CheckBox _includeUnknownCheckBox;

    public IReadOnlyList<MepSystemOption> SelectedSystems { get; private set; } = Array.Empty<MepSystemOption>();
    public string DraftingViewName => _viewNameBox.Text.Trim();
    public bool GroupRepeatedTerminals => _groupTerminalsCheckBox.Checked;
    public bool IncludeUnknownSystemDiagnostics => _includeUnknownCheckBox.Checked;

    public SystemSelectionDialog(
        IReadOnlyList<MepSystemOption> options,
        bool groupRepeatedTerminalsDefault = true,
        string defaultViewName = "ACMV_MEP_Schematic")
        : base("ACMV - Generate Schematic", new Size(640, 560), new Size(420, 340))
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;

        _listBox = Ui.CheckedList();
        foreach (var option in _options)
            _listBox.Items.Add(option.DisplayLabel, isChecked: false);

        var pickButtons = Ui.Line(
            (Ui.Button("Select All", () => Ui.SetAll(_listBox, _ => true)), 0),
            (Ui.Button("Piping Only", () => Ui.SetAll(_listBox, i => _options[i].Descriptor.Medium == MepMedium.Piping)), 0),
            (Ui.Button("Duct Only", () => Ui.SetAll(_listBox, i => _options[i].Descriptor.Medium == MepMedium.Ductwork)), 0),
            (Ui.Button("Clear", () => Ui.SetAll(_listBox, _ => false)), 0));

        _viewNameBox = new System.Windows.Forms.TextBox { Text = defaultViewName };
        _groupTerminalsCheckBox = Ui.Check("Group repeated terminals by branch (e.g. \"SAD x 12\", \"SPR x 8\")", groupRepeatedTerminalsDefault);
        _includeUnknownCheckBox = Ui.Check("Flag MEP elements with unknown system in Diagnostics CSV", true);

        var btnOk = Ui.Button("Generate Schematic");
        btnOk.Click += (_, _) =>
        {
            var picked = new List<MepSystemOption>();
            foreach (int idx in _listBox.CheckedIndices)
                picked.Add(_options[idx]);

            if (picked.Count == 0)
            {
                MessageBox.Show(
                    this,
                    "Please select at least one MEP system.",
                    "ACMV - Selection Required",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }

            if (string.IsNullOrWhiteSpace(_viewNameBox.Text))
            {
                MessageBox.Show(
                    this,
                    "Please enter a Drafting View name.",
                    "ACMV - View Name Required",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }

            SelectedSystems = picked;
            DialogResult = DialogResult.OK;
            Close();
        };

        var btnCancel = Ui.CancelButton();
        AcceptButton = btnOk;
        CancelButton = btnCancel;

        SetContent(
            Ui.Rows(
                (Ui.Text("Select one or more MEP systems (Piping and/or Ductwork) to draw together in a Drafting View:"), 0),
                (_listBox, 100),
                (pickButtons, 0),
                (Ui.Text("Target Drafting View name (existing view is updated in place, preserving user annotations):"), 0),
                (_viewNameBox, 0),
                (_groupTerminalsCheckBox, 0),
                (_includeUnknownCheckBox, 0)),
            Ui.Footer([], [btnOk, btnCancel]));
    }
}
