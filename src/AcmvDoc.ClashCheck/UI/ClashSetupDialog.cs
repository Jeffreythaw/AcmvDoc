using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using AcmvDoc.Dialogs;
using AcmvDoc.ClashCheck.Services;
using AcmvDoc.Core.ClashCheck;
using AcmvDoc.Core.Models;
using WinFormsColor = System.Drawing.Color;

namespace AcmvDoc.ClashCheck.UI;

/// <summary>
/// Setup dialog for selecting ACMV categories (Side A), clash-against categories (Side B),
/// host/linked models, check scope (Whole Model / Active View / Levels), and clearance (mm).
/// </summary>
public sealed class ClashSetupDialog : ScaledDialog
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
        string activeViewName, Action selfTest)
        : base("ACMV Clash Check - Setup", new Size(980, 700), new Size(700, 460))
    {
        _config = config ?? ClashCheckConfig.CreateDefault();
        _links = links;
        _levels = levels;

        _sideAList = Ui.CheckedList();
        foreach (var opt in ClashCategoryCatalog.AcmvSideOptions)
            _sideAList.Items.Add(opt.DisplayName, opt.DefaultSelected);

        _sideBList = Ui.CheckedList();
        foreach (var opt in ClashCategoryCatalog.TargetSideOptions)
            _sideBList.Items.Add(opt.DisplayName, opt.DefaultSelected);

        _chkHost = Ui.Check("Host Model", true);
        _linksList = Ui.CheckedList();
        foreach (var l in _links)
        {
            var dateStr = l.LastModifiedUtc.HasValue
                ? l.LastModifiedUtc.Value.ToOffset(TimeSpan.FromHours(8)).ToString("dd MMM yyyy", CultureInfo.InvariantCulture)
                : "Date N/A";
            var state = l.IsLoaded ? "Loaded" : "UNLOADED";
            _linksList.Items.Add($"{l.FileName} [{state}, {dateStr}]", true);
        }

        _rbWholeModel = Ui.Radio("Whole Model", isChecked: true);
        _rbActiveView = Ui.Radio("Active View:");
        _rbLevels = Ui.Radio("Selected Level(s):");
        _levelsList = Ui.CheckedList();
        _levelsList.Enabled = false;
        foreach (var lvl in _levels)
            _levelsList.Items.Add($"{lvl.Name} ({lvl.ElevationMm:0} mm)", false);

        _rbLevels.CheckedChanged += (_, _) => _levelsList.Enabled = _rbLevels.Checked;

        _numClearance = new NumericUpDown
        {
            Width = 120,
            Minimum = -1000,
            Maximum = 5000,
            DecimalPlaces = 0,
            Increment = 10,
            Value = (decimal)Math.Clamp(_config.DefaultClearanceMm, -1000, 5000)
        };
        _lblClearanceWarn = Ui.Text(string.Empty, bold: true, WinFormsColor.DarkRed);
        _numClearance.ValueChanged += (_, _) => UpdateClearanceWarning();
        UpdateClearanceWarning();

        var insulationInfo = Ui.Text(
            $"If insulation is not modeled:\n- Assumed duct insulation: {_config.AssumedDuctInsulationMm:0.#} mm\n- Assumed pipe insulation: {_config.AssumedPipeInsulationMm:0.#} mm\nResults using assumed thickness are marked 'assumed' (Uncertain).\n\nLink alignment tolerance: {_config.LinkAlignmentToleranceMm:0.#} mm\n(Editable in acmv-doc-config.json)",
            color: WinFormsColor.DimGray);

        var btnRun = Ui.Button("Next: Pre-Check ->");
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

        var btnCancel = Ui.CancelButton();
        AcceptButton = btnRun;
        CancelButton = btnCancel;

        var categories = Ui.Columns(
            (Ui.Rows((Ui.Text("ACMV Side (Side A):", bold: true), 0), (_sideAList, 100)), 33),
            (Ui.Rows((Ui.Text("Check Against (Side B):", bold: true), 0), (_sideBList, 100)), 33),
            (Ui.Rows((Ui.Text("Models (Host & Linked):", bold: true), 0), (_chkHost, 0), (_linksList, 100)), 34));

        var scopeGroup = Ui.Group("Check Scope", Ui.Rows((_rbWholeModel, 0), (_rbActiveView, 0), (Ui.Text(activeViewName, color: WinFormsColor.DimGray), 0), (_rbLevels, 0), (_levelsList, 100)));
        var clearanceGroup = Ui.Group(
            "Clearance & Insulation Settings",
            Ui.Rows(
                (Ui.Text("Clearance (mm, outside insulation):"), 0),
                (Ui.Line((_numClearance, 0)), 0),
                (_lblClearanceWarn, 0),
                (insulationInfo, 100)));

        SetContent(
            Ui.Rows(
                (categories, 44),
                (Ui.Columns((scopeGroup, 55), (clearanceGroup, 45)), 56),
                (Ui.Text("Read-only geometry check: ducts, pipes, and other model elements are never moved or edited.", color: WinFormsColor.DarkSlateGray), 0)),
            Ui.Footer([Ui.Button("Self-test", selfTest)], [btnRun, btnCancel]));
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
