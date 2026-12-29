using System.Drawing;
using System.Windows.Forms;
using AcmvDoc.Core.Schematic;
using AcmvDoc.Schematic.Services;
using WinFormsColor = System.Drawing.Color;

namespace AcmvDoc.Schematic.UI;

/// <summary>
/// Modal MEP system-picker dialog shown BEFORE starting any Revit Transaction.
/// Lists all PipingSystem and MechanicalSystem definitions read dynamically from the model.
/// Cancelling or closing returns DialogResult.Cancel and makes zero model changes.
/// </summary>
public sealed class SystemSelectionDialog : System.Windows.Forms.Form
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
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;

        Text = "ACMV - Generate Schematic";
        Width = 580;
        Height = 500;
        MinimumSize = new Size(520, 440);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.5f);

        var introLabel = new Label
        {
            Text = "Select one or more MEP systems (Piping and/or Ductwork) to draw together in a Drafting View:",
            Left = 16,
            Top = 14,
            Width = 532,
            Height = 32
        };

        _listBox = new CheckedListBox
        {
            Left = 16,
            Top = 50,
            Width = 532,
            Height = 228,
            CheckOnClick = true
        };

        for (var i = 0; i < _options.Count; i++)
        {
            _listBox.Items.Add(_options[i].DisplayLabel, isChecked: false);
        }

        var btnSelectAll = new Button
        {
            Text = "Select All",
            Left = 16,
            Top = 286,
            Width = 96,
            Height = 28
        };
        btnSelectAll.Click += (_, _) =>
        {
            for (var i = 0; i < _listBox.Items.Count; i++)
                _listBox.SetItemChecked(i, true);
        };

        var btnPiping = new Button
        {
            Text = "Piping Only",
            Left = 120,
            Top = 286,
            Width = 104,
            Height = 28
        };
        btnPiping.Click += (_, _) =>
        {
            for (var i = 0; i < _options.Count; i++)
                _listBox.SetItemChecked(i, _options[i].Descriptor.Medium == MepMedium.Piping);
        };

        var btnDuct = new Button
        {
            Text = "Duct Only",
            Left = 232,
            Top = 286,
            Width = 96,
            Height = 28
        };
        btnDuct.Click += (_, _) =>
        {
            for (var i = 0; i < _options.Count; i++)
                _listBox.SetItemChecked(i, _options[i].Descriptor.Medium == MepMedium.Ductwork);
        };

        var btnClear = new Button
        {
            Text = "Clear",
            Left = 336,
            Top = 286,
            Width = 80,
            Height = 28
        };
        btnClear.Click += (_, _) =>
        {
            for (var i = 0; i < _listBox.Items.Count; i++)
                _listBox.SetItemChecked(i, false);
        };

        var viewNameLabel = new Label
        {
            Text = "Target Drafting View name (existing view is updated in place, preserving user annotations):",
            Left = 16,
            Top = 324,
            Width = 532,
            Height = 20
        };

        _viewNameBox = new System.Windows.Forms.TextBox
        {
            Left = 16,
            Top = 346,
            Width = 532,
            Text = defaultViewName
        };

        _groupTerminalsCheckBox = new System.Windows.Forms.CheckBox
        {
            Text = "Group repeated terminals by branch (e.g. \"SAD x 12\", \"SPR x 8\")",
            Left = 16,
            Top = 376,
            Width = 532,
            Checked = groupRepeatedTerminalsDefault
        };

        _includeUnknownCheckBox = new System.Windows.Forms.CheckBox
        {
            Text = "Flag MEP elements with unknown system in Diagnostics CSV",
            Left = 16,
            Top = 400,
            Width = 532,
            Checked = true
        };

        var btnOk = new Button
        {
            Text = "Generate Schematic",
            Left = 312,
            Top = 432,
            Width = 140,
            Height = 30
        };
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

        var btnCancel = new Button
        {
            Text = "Cancel",
            Left = 460,
            Top = 432,
            Width = 88,
            Height = 30,
            DialogResult = DialogResult.Cancel
        };

        AcceptButton = btnOk;
        CancelButton = btnCancel;
        BackColor = WinFormsColor.White;

        Controls.AddRange(
        [
            introLabel,
            _listBox,
            btnSelectAll,
            btnPiping,
            btnDuct,
            btnClear,
            viewNameLabel,
            _viewNameBox,
            _groupTerminalsCheckBox,
            _includeUnknownCheckBox,
            btnOk,
            btnCancel
        ]);
    }
}
