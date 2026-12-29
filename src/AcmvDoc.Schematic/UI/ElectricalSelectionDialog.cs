using System.Drawing;
using System.Windows.Forms;
using Autodesk.Revit.DB;
using AcmvDoc.Schematic.Services;
using WinFormsColor = System.Drawing.Color;

namespace AcmvDoc.Schematic.UI;

/// <summary>
/// Modal Electrical SLD panel selection dialog shown BEFORE any Revit Transaction.
/// </summary>
public sealed class ElectricalSelectionDialog : System.Windows.Forms.Form
{
    private readonly IReadOnlyList<ElectricalPanelOption> _options;
    private readonly CheckedListBox _listBox;
    private readonly System.Windows.Forms.TextBox _viewNameBox;

    public IReadOnlyList<ElementId> SelectedPanelIds { get; private set; } = Array.Empty<ElementId>();
    public string DraftingViewName => _viewNameBox.Text.Trim();

    public ElectricalSelectionDialog(
        IReadOnlyList<ElectricalPanelOption> options,
        string defaultViewName = "ACMV_Electrical_SLD")
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;

        Text = "ACMV - Generate Electrical SLD";
        Width = 560;
        Height = 450;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.5f);
        BackColor = WinFormsColor.White;

        var label = new Label
        {
            Text = "Select electrical switchboards / panels (MSB, SMSB, DB) to build the Single-Line Diagram:",
            Left = 16,
            Top = 14,
            Width = 512,
            Height = 32
        };

        _listBox = new CheckedListBox
        {
            Left = 16,
            Top = 50,
            Width = 512,
            Height = 230,
            CheckOnClick = true
        };

        foreach (var opt in _options)
            _listBox.Items.Add(opt.DisplayLabel, isChecked: true);

        var btnAll = new Button { Text = "Select All", Left = 16, Top = 288, Width = 96, Height = 28 };
        btnAll.Click += (_, _) =>
        {
            for (var i = 0; i < _listBox.Items.Count; i++) _listBox.SetItemChecked(i, true);
        };

        var btnClear = new Button { Text = "Clear", Left = 120, Top = 288, Width = 80, Height = 28 };
        btnClear.Click += (_, _) =>
        {
            for (var i = 0; i < _listBox.Items.Count; i++) _listBox.SetItemChecked(i, false);
        };

        var viewLbl = new Label
        {
            Text = "Target Drafting View name (existing view updated in place, preserving user annotations):",
            Left = 16,
            Top = 326,
            Width = 512,
            Height = 20
        };

        _viewNameBox = new System.Windows.Forms.TextBox
        {
            Left = 16,
            Top = 348,
            Width = 512,
            Text = defaultViewName
        };

        var btnOk = new Button { Text = "Run Pre-Check", Left = 296, Top = 384, Width = 136, Height = 30 };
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

        var btnCancel = new Button { Text = "Cancel", Left = 440, Top = 384, Width = 88, Height = 30, DialogResult = DialogResult.Cancel };

        AcceptButton = btnOk;
        CancelButton = btnCancel;
        Controls.AddRange([label, _listBox, btnAll, btnClear, viewLbl, _viewNameBox, btnOk, btnCancel]);
    }
}
