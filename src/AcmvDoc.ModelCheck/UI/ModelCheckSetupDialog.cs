using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using AcmvDoc.Core.ClashCheck;
using AcmvDoc.Core.ModelCheck;
using AcmvDoc.Core.Models;
using AcmvDoc.ModelCheck.Services;
using WinFormsColor = System.Drawing.Color;

namespace AcmvDoc.ModelCheck.UI;

/// <summary>
/// Setup dialog for ACMV Model Check:
/// - Rule toggles (all 12 rules)
/// - Models: Host (checked by default) + optional Revit links (unchecked by default)
/// - Scope: Whole Model, Active View, or Selected Level(s)
/// - Tag Check plan views selection (Rule 10 reports Not Checked if none chosen).
/// </summary>
public sealed class ModelCheckSetupDialog : System.Windows.Forms.Form
{
    private readonly IReadOnlyList<ModelCheckLinkItem> _links;
    private readonly IReadOnlyList<LevelSnapshot> _levels;
    private readonly IReadOnlyList<PlanViewChoice> _planViews;

    private readonly CheckedListBox _rulesList;
    private readonly CheckBox _chkHost;
    private readonly CheckedListBox _linksList;
    private readonly RadioButton _rbWholeModel;
    private readonly RadioButton _rbActiveView;
    private readonly RadioButton _rbLevels;
    private readonly CheckedListBox _levelsList;
    private readonly CheckedListBox _tagViewsList;

    public bool IncludeHostModel => _chkHost.Checked;

    public ModelCheckScopeKind SelectedScope =>
        _rbActiveView.Checked ? ModelCheckScopeKind.ActiveView
        : _rbLevels.Checked ? ModelCheckScopeKind.Levels
        : ModelCheckScopeKind.WholeModel;

    public ModelCheckSetupDialog(
        ModelCheckConfig config,
        IReadOnlyList<ModelCheckLinkItem> links,
        IReadOnlyList<LevelSnapshot> levels,
        IReadOnlyList<PlanViewChoice> planViews,
        string activeViewName)
    {
        ArgumentNullException.ThrowIfNull(config);
        _links = links;
        _levels = levels;
        _planViews = planViews;

        Text = "ACMV Model Check - Setup (Report Only)";
        Width = 980;
        Height = 670;
        MinimumSize = new Size(920, 610);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.Sizable;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.0f);
        BackColor = WinFormsColor.White;

        // Column 1: Rules
        var lblRules = new Label { Text = "Rules to Run (thresholds in acmv-doc-config.json):", Left = 14, Top = 12, Width = 340, Font = new Font("Segoe UI", 9.0f, FontStyle.Bold) };
        _rulesList = new CheckedListBox { Left = 14, Top = 34, Width = 340, Height = 264, CheckOnClick = true };
        foreach (var r in ModelCheckRuleCatalog.AllRules)
            _rulesList.Items.Add($"{(int)r.Id:00} {r.Code} - {r.Name}", r.DefaultEnabled);

        var btnAllRules = new Button { Text = "All", Left = 14, Top = 304, Width = 64, Height = 24 };
        btnAllRules.Click += (_, _) => SetAllChecked(_rulesList, true);
        var btnNoRules = new Button { Text = "None", Left = 84, Top = 304, Width = 64, Height = 24 };
        btnNoRules.Click += (_, _) => SetAllChecked(_rulesList, false);

        var lblThresholds = new Label
        {
            Text = string.Create(CultureInfo.InvariantCulture,
                $"Active thresholds:\n- Elbow min R/W: {config.MinElbowRadiusRatio:0.0} (pipe elbows: {(config.CheckPipeElbows ? "ON" : "OFF")})\n- Max aspect ratio: {config.MaxAspectRatio:0.0}:1 (warning)\n- Disconnected gap: {config.DisconnectedGapMm:0.0} mm\n- Max level offset: {config.MaxLevelOffsetMm:0.0} mm\n- Family allow-list: {(config.AllowedFamilyTypes.Count == 0 ? "empty (Not Checked)" : $"{config.AllowedFamilyTypes.Count} entries")}\n- Material allow-list: {(config.AllowedMaterials.Count == 0 ? "empty (Not Checked)" : $"{config.AllowedMaterials.Count} entries")}"),
            Left = 14,
            Top = 336,
            Width = 340,
            Height = 140,
            ForeColor = WinFormsColor.DimGray,
            Font = new Font("Segoe UI", 8.2f)
        };

        // Column 2: Scope + Levels
        var grpScope = new GroupBox
        {
            Text = "Check Scope",
            Left = 368,
            Top = 12,
            Width = 300,
            Height = 320
        };

        _rbWholeModel = new RadioButton { Text = "Whole Model", Left = 12, Top = 24, Width = 270, Checked = true };
        _rbActiveView = new RadioButton { Text = $"Active View ({activeViewName})", Left = 12, Top = 50, Width = 274 };
        _rbLevels = new RadioButton { Text = "Selected Level(s):", Left = 12, Top = 76, Width = 270 };

        _levelsList = new CheckedListBox
        {
            Left = 12,
            Top = 102,
            Width = 274,
            Height = 204,
            CheckOnClick = true,
            Enabled = false
        };
        foreach (var lvl in _levels)
            _levelsList.Items.Add(string.Create(CultureInfo.InvariantCulture, $"{lvl.Name} ({lvl.ElevationMm:0.0} mm)"), false);

        _rbLevels.CheckedChanged += (_, _) => _levelsList.Enabled = _rbLevels.Checked;
        grpScope.Controls.AddRange([_rbWholeModel, _rbActiveView, _rbLevels, _levelsList]);

        // Models group (default host only; links optional)
        var grpModels = new GroupBox
        {
            Text = "Models (Default: Host Only; Links Optional)",
            Left = 368,
            Top = 342,
            Width = 300,
            Height = 190
        };

        _chkHost = new CheckBox { Text = "Host Model", Left = 12, Top = 24, Width = 270, Checked = true };
        _linksList = new CheckedListBox { Left = 12, Top = 50, Width = 274, Height = 128, CheckOnClick = true };
        foreach (var l in _links)
        {
            var state = l.IsLoaded ? "Loaded" : "UNLOADED";
            _linksList.Items.Add($"{l.FileName} [{state}]", false);
        }
        grpModels.Controls.AddRange([_chkHost, _linksList]);

        // Column 3: Tag Check Plan Views
        var grpTagViews = new GroupBox
        {
            Text = "Plan Views for Rule 10 (TAG)",
            Left = 682,
            Top = 12,
            Width = 270,
            Height = 520
        };

        var lblTagHint = new Label
        {
            Text = "Select plan view(s) to check for untagged visible ACMV elements. If none are chosen, Rule 10 reports Not Checked.",
            Left = 10,
            Top = 22,
            Width = 248,
            Height = 46,
            ForeColor = WinFormsColor.DimGray,
            Font = new Font("Segoe UI", 8.2f)
        };

        _tagViewsList = new CheckedListBox
        {
            Left = 10,
            Top = 72,
            Width = 248,
            Height = 406,
            CheckOnClick = true
        };
        foreach (var pv in _planViews)
            _tagViewsList.Items.Add($"{pv.ViewName} [{pv.ViewTypeName}]", false);

        var btnAllViews = new Button { Text = "All", Left = 10, Top = 486, Width = 64, Height = 24 };
        btnAllViews.Click += (_, _) => SetAllChecked(_tagViewsList, true);
        var btnNoViews = new Button { Text = "None", Left = 80, Top = 486, Width = 64, Height = 24 };
        btnNoViews.Click += (_, _) => SetAllChecked(_tagViewsList, false);

        grpTagViews.Controls.AddRange([lblTagHint, _tagViewsList, btnAllViews, btnNoViews]);

        // Bottom notice & buttons
        var lblNotice = new Label
        {
            Text = ModelCheckRuleCatalog.ReportOnlyNotice,
            Left = 14,
            Top = 544,
            Width = 938,
            Height = 32,
            ForeColor = WinFormsColor.DarkSlateGray,
            Font = new Font("Segoe UI", 8.2f)
        };

        var btnRun = new Button
        {
            Text = "Run Model Check",
            Left = 708,
            Top = 584,
            Width = 140,
            Height = 32,
            Anchor = AnchorStyles.Bottom | AnchorStyles.Right
        };
        btnRun.Click += (_, _) => ValidateAndAccept();

        var btnCancel = new Button
        {
            Text = "Cancel",
            Left = 856,
            Top = 584,
            Width = 96,
            Height = 32,
            DialogResult = DialogResult.Cancel,
            Anchor = AnchorStyles.Bottom | AnchorStyles.Right
        };

        AcceptButton = btnRun;
        CancelButton = btnCancel;

        Controls.AddRange([
            lblRules, _rulesList, btnAllRules, btnNoRules, lblThresholds,
            grpScope, grpModels, grpTagViews, lblNotice, btnRun, btnCancel
        ]);
    }

    private void ValidateAndAccept()
    {
        if (GetSelectedRules().Count == 0)
        {
            MessageBox.Show(this, "Select at least one rule to run.", "ACMV Model Check", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (!IncludeHostModel && GetSelectedLinkUniqueIds().Count == 0)
        {
            MessageBox.Show(this, "Select the Host model and/or at least one Linked model.", "ACMV Model Check", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (SelectedScope == ModelCheckScopeKind.Levels && GetSelectedLevelNames().Count == 0)
        {
            MessageBox.Show(this, "Select at least one Level when using Level scope.", "ACMV Model Check", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        DialogResult = DialogResult.OK;
        Close();
    }

    public HashSet<ModelCheckRuleId> GetSelectedRules()
    {
        var set = new HashSet<ModelCheckRuleId>();
        for (var i = 0; i < ModelCheckRuleCatalog.AllRules.Count; i++)
        {
            if (_rulesList.GetItemChecked(i))
                set.Add(ModelCheckRuleCatalog.AllRules[i].Id);
        }
        return set;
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

    public IReadOnlyList<long> GetSelectedPlanViewIds()
    {
        var ids = new List<long>();
        for (var i = 0; i < _planViews.Count; i++)
        {
            if (_tagViewsList.GetItemChecked(i))
                ids.Add(_planViews[i].ViewId);
        }
        return ids;
    }

    private static void SetAllChecked(CheckedListBox list, bool value)
    {
        for (var i = 0; i < list.Items.Count; i++)
            list.SetItemChecked(i, value);
    }
}
