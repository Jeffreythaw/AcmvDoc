using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using AcmvDoc.ClashCheck.Services;
using AcmvDoc.Core.ClashCheck;
using AcmvDoc.Core.Models;
using WinFormsColor = System.Drawing.Color;

namespace AcmvDoc.ClashCheck.UI;

/// <summary>
/// Setup dialog for selecting ACMV categories (Side A), clash-against categories (Side B),
/// host/linked models, check scope (Whole Model / Active View / Levels), and clearance (mm).
/// </summary>
public sealed class ClashSetupDialog : System.Windows.Forms.Form
{
    private readonly ClashCheckConfig _config;
    private readonly IReadOnlyList<LinkSelectionItem> _links;
    private readonly IReadOnlyList<LevelSnapshot> _levels;
    private readonly CheckedListBox _sideAList;
    private readonly CheckedListBox _sideBList;
    private readonly CheckBox _chkHost;
    private readonly CheckedListBox _linksList;
    private readonly RadioButton _rbWholeModel;
    private readonly RadioButton _rbActiveView;
    private readonly RadioButton _rbLevels;
    private readonly CheckedListBox _levelsList;
    private readonly NumericUpDown _numClearance;
    private readonly Label _lblClearanceWarn;

    public bool IncludeHostModel => _chkHost.Checked;
    public double ClearanceMm => (double)_numClearance.Value;

    public ClashScopeKind SelectedScope =>
        _rbActiveView.Checked ? ClashScopeKind.ActiveView
        : _rbLevels.Checked ? ClashScopeKind.Levels
        : ClashScopeKind.WholeModel;

    public ClashSetupDialog(
        ClashCheckConfig config,
        IReadOnlyList<LinkSelectionItem> links,
        IReadOnlyList<LevelSnapshot> levels,
        string activeViewName)
    {
        _config = config ?? ClashCheckConfig.CreateDefault();
        _links = links;
        _levels = levels;

        Text = "ACMV Clash Check - Setup";
        Width = 920;
        Height = 640;
        MinimumSize = new Size(860, 580);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.Sizable;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.0f);
        BackColor = WinFormsColor.White;

        var lblA = new Label { Text = "ACMV Side (Side A):", Left = 14, Top = 12, Width = 280, Font = new Font("Segoe UI", 9.0f, FontStyle.Bold) };
        _sideAList = new CheckedListBox { Left = 14, Top = 34, Width = 280, Height = 210, CheckOnClick = true };
        foreach (var opt in ClashCategoryCatalog.AcmvSideOptions)
            _sideAList.Items.Add(opt.DisplayName, opt.DefaultSelected);

        var lblB = new Label { Text = "Check Against (Side B):", Left = 310, Top = 12, Width = 290, Font = new Font("Segoe UI", 9.0f, FontStyle.Bold) };
        _sideBList = new CheckedListBox { Left = 310, Top = 34, Width = 290, Height = 210, CheckOnClick = true };
        foreach (var opt in ClashCategoryCatalog.TargetSideOptions)
            _sideBList.Items.Add(opt.DisplayName, opt.DefaultSelected);

        var lblModels = new Label { Text = "Models (Host & Linked):", Left = 616, Top = 12, Width = 274, Font = new Font("Segoe UI", 9.0f, FontStyle.Bold) };
        _chkHost = new CheckBox { Text = "Host Model", Left = 616, Top = 34, Width = 270, Checked = true };
        _linksList = new CheckedListBox { Left = 616, Top = 60, Width = 274, Height = 184, CheckOnClick = true };
        foreach (var l in _links)
        {
            var dateStr = l.LastModifiedUtc.HasValue
                ? l.LastModifiedUtc.Value.ToOffset(TimeSpan.FromHours(8)).ToString("dd MMM yyyy", CultureInfo.InvariantCulture)
                : "Date N/A";
            var state = l.IsLoaded ? "Loaded" : "UNLOADED";
            _linksList.Items.Add($"{l.FileName} [{state}, {dateStr}]", true);
        }

        // Scope group
        var grpScope = new GroupBox
        {
            Text = "Check Scope",
            Left = 14,
            Top = 258,
            Width = 586,
            Height = 255
        };

        _rbWholeModel = new RadioButton { Text = "Whole Model", Left = 14, Top = 24, Width = 160, Checked = true };
        _rbActiveView = new RadioButton { Text = $"Active View ({activeViewName})", Left = 180, Top = 24, Width = 390 };
        _rbLevels = new RadioButton { Text = "Selected Level(s):", Left = 14, Top = 52, Width = 200 };

        _levelsList = new CheckedListBox
        {
            Left = 14,
            Top = 78,
            Width = 556,
            Height = 162,
            CheckOnClick = true,
            Enabled = false
        };
        foreach (var lvl in _levels)
            _levelsList.Items.Add($"{lvl.Name} ({lvl.ElevationMm:0} mm)", false);

        _rbLevels.CheckedChanged += (_, _) => _levelsList.Enabled = _rbLevels.Checked;
        grpScope.Controls.AddRange([_rbWholeModel, _rbActiveView, _rbLevels, _levelsList]);

        // Clearance & insulation settings group
        var grpClearance = new GroupBox
        {
            Text = "Clearance & Insulation Settings",
            Left = 616,
            Top = 258,
            Width = 274,
            Height = 255
        };

        var lblClearance = new Label { Text = "Clearance (mm, outside insulation):", Left = 12, Top = 26, Width = 248 };
        _numClearance = new NumericUpDown
        {
            Left = 12,
            Top = 48,
            Width = 120,
            Minimum = -1000,
            Maximum = 5000,
            DecimalPlaces = 0,
            Increment = 10,
            Value = (decimal)Math.Clamp(_config.DefaultClearanceMm, -1000, 5000)
        };

        _lblClearanceWarn = new Label
        {
            Left = 12,
            Top = 78,
            Width = 248,
            Height = 46,
            ForeColor = WinFormsColor.DarkRed,
            Font = new Font("Segoe UI", 8.5f, FontStyle.Bold)
        };
        _numClearance.ValueChanged += (_, _) => UpdateClearanceWarning();
        UpdateClearanceWarning();

        var lblInsInfo = new Label
        {
            Text = $"If insulation is not modeled:\n- Assumed duct insulation: {_config.AssumedDuctInsulationMm:0.#} mm\n- Assumed pipe insulation: {_config.AssumedPipeInsulationMm:0.#} mm\nResults using assumed thickness are marked 'assumed' (Uncertain).\n\nLink alignment tolerance: {_config.LinkAlignmentToleranceMm:0.#} mm\n(Editable in acmv-doc-config.json)",
            Left = 12,
            Top = 130,
            Width = 250,
            Height = 114,
            ForeColor = WinFormsColor.DimGray,
            Font = new Font("Segoe UI", 8.2f)
        };

        grpClearance.Controls.AddRange([lblClearance, _numClearance, _lblClearanceWarn, lblInsInfo]);

        var lblNote = new Label
        {
            Text = "Read-only geometry check: ducts, pipes, and other model elements are never moved or edited.",
            Left = 14,
            Top = 524,
            Width = 876,
            Height = 20,
            ForeColor = WinFormsColor.DarkSlateGray
        };

        var btnRun = new Button
        {
            Text = "Next: Pre-Check ->",
            Left = 640,
            Top = 554,
            Width = 148,
            Height = 32,
            Anchor = AnchorStyles.Bottom | AnchorStyles.Right
        };
        btnRun.Click += (_, _) =>
        {
            if (GetSelectedSideACategories().Count == 0 || GetSelectedSideBCategories().Count == 0)
            {
                MessageBox.Show(this, "Select at least one category on both Side A (ACMV) and Side B (Check Against).", "ACMV Clash Check", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!IncludeHostModel && GetSelectedLinkUniqueIds().Count == 0)
            {
                MessageBox.Show(this, "Select the Host model and/or at least one Linked model.", "ACMV Clash Check", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (SelectedScope == ClashScopeKind.Levels && GetSelectedLevelNames().Count == 0)
            {
                MessageBox.Show(this, "Select at least one Level when using Level scope.", "ACMV Clash Check", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            DialogResult = DialogResult.OK;
            Close();
        };

        var btnCancel = new Button
        {
            Text = "Cancel",
            Left = 796,
            Top = 554,
            Width = 94,
            Height = 32,
            DialogResult = DialogResult.Cancel,
            Anchor = AnchorStyles.Bottom | AnchorStyles.Right
        };

        AcceptButton = btnRun;
        CancelButton = btnCancel;

        Controls.AddRange([lblA, _sideAList, lblB, _sideBList, lblModels, _chkHost, _linksList, grpScope, grpClearance, lblNote, btnRun, btnCancel]);
    }

    public IReadOnlyList<string> GetSelectedSideACategories()
    {
        var cats = new List<string>();
        for (var i = 0; i < ClashCategoryCatalog.AcmvSideOptions.Count; i++)
        {
            if (_sideAList.GetItemChecked(i))
                cats.AddRange(ClashCategoryCatalog.AcmvSideOptions[i].BuiltInCategories);
        }
        return cats;
    }

    public IReadOnlyList<string> GetSelectedSideBCategories()
    {
        var cats = new List<string>();
        for (var i = 0; i < ClashCategoryCatalog.TargetSideOptions.Count; i++)
        {
            if (_sideBList.GetItemChecked(i))
                cats.AddRange(ClashCategoryCatalog.TargetSideOptions[i].BuiltInCategories);
        }
        return cats;
    }

    public IReadOnlyList<string> GetSelectedLinkUniqueIds()
    {
        var ids = new List<string>();
        for (var i = 0; i < _links.Count; i++)
        {
            if (_linksList.GetItemChecked(i))
                ids.Add(_links[i].LinkUniqueId);
        }
        return ids;
    }

    public IReadOnlyList<string> GetSelectedLevelNames()
    {
        var names = new List<string>();
        for (var i = 0; i < _levels.Count; i++)
        {
            if (_levelsList.GetItemChecked(i))
                names.Add(_levels[i].Name);
        }
        return names;
    }

    private void UpdateClearanceWarning()
    {
        var val = (double)_numClearance.Value;
        if (val < _config.ClearanceWarningMinMm)
        {
            _lblClearanceWarn.Text = $"WARNING: Clearance < {_config.ClearanceWarningMinMm:0.#} mm is abnormal.";
        }
        else if (val > _config.ClearanceWarningMaxMm)
        {
            _lblClearanceWarn.Text = $"WARNING: Clearance > {_config.ClearanceWarningMaxMm:0.#} mm is unusually large. Confirm intent.";
        }
        else
        {
            _lblClearanceWarn.Text = string.Empty;
        }
    }
}
