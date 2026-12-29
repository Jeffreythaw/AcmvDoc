using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using AcmvDoc.Dialogs;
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
public sealed class ModelCheckSetupDialog : ScaledDialog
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
        : base("ACMV Model Check - Setup (Report Only)", new Size(1060, 720), new Size(760, 440))
    {
        ArgumentNullException.ThrowIfNull(config);
        _links = links;
        _levels = levels;
        _planViews = planViews;

        _rulesList = Ui.CheckedList();
        foreach (var r in ModelCheckRuleCatalog.AllRules)
            _rulesList.Items.Add($"{(int)r.Id:00} {r.Code} - {r.Name}", r.DefaultEnabled);

        var thresholds = Ui.Text(
            string.Create(CultureInfo.InvariantCulture,
                $"Active thresholds:\n- Elbow min R/W: {config.MinElbowRadiusRatio:0.0} (pipe elbows: {(config.CheckPipeElbows ? "ON" : "OFF")})\n- Max aspect ratio: {config.MaxAspectRatio:0.0}:1 (warning)\n- Disconnected gap: {config.DisconnectedGapMm:0.0} mm\n- Max level offset: {config.MaxLevelOffsetMm:0.0} mm\n- Family allow-list: {(config.AllowedFamilyTypes.Count == 0 ? "empty (Not Checked)" : $"{config.AllowedFamilyTypes.Count} entries")}\n- Material allow-list: {(config.AllowedMaterials.Count == 0 ? "empty (Not Checked)" : $"{config.AllowedMaterials.Count} entries")}"),
            color: WinFormsColor.DimGray);

        _rbWholeModel = Ui.Radio("Whole Model", isChecked: true);
        _rbActiveView = Ui.Radio("Active View:");
        _rbLevels = Ui.Radio("Selected Level(s):");
        _levelsList = Ui.CheckedList();
        _levelsList.Enabled = false;
        foreach (var lvl in _levels)
            _levelsList.Items.Add(string.Create(CultureInfo.InvariantCulture, $"{lvl.Name} ({lvl.ElevationMm:0.0} mm)"), false);

        _rbLevels.CheckedChanged += (_, _) => _levelsList.Enabled = _rbLevels.Checked;

        _chkHost = Ui.Check("Host Model", true);
        _linksList = Ui.CheckedList();
        foreach (var l in _links)
        {
            var state = l.IsLoaded ? "Loaded" : "UNLOADED";
            _linksList.Items.Add($"{l.FileName} [{state}]", false);
        }

        _tagViewsList = Ui.CheckedList();
        foreach (var pv in _planViews)
            _tagViewsList.Items.Add($"{pv.ViewName} [{pv.ViewTypeName}]", false);

        var btnRun = Ui.Button("Run Model Check", ValidateAndAccept);
        var btnCancel = Ui.CancelButton();
        AcceptButton = btnRun;
        CancelButton = btnCancel;

        var rulesColumn = Ui.Rows(
            (Ui.Text("Rules to Run (thresholds in acmv-doc-config.json):", bold: true), 0),
            (_rulesList, 100),
            (AllOrNone(_rulesList), 0),
            (thresholds, 0));
        var scopeColumn = Ui.Rows(
            (Ui.Group("Check Scope", Ui.Rows((_rbWholeModel, 0), (_rbActiveView, 0), (Ui.Text(activeViewName, color: WinFormsColor.DimGray), 0), (_rbLevels, 0), (_levelsList, 100))), 60),
            (Ui.Group("Models (Default: Host Only; Links Optional)", Ui.Rows((_chkHost, 0), (_linksList, 100))), 40));
        var tagViewsColumn = Ui.Group(
            "Plan Views for Rule 10 (TAG)",
            Ui.Rows(
                (Ui.Text("Select plan view(s) to check for untagged visible ACMV elements. If none are chosen, Rule 10 reports Not Checked.", color: WinFormsColor.DimGray), 0),
                (_tagViewsList, 100),
                (AllOrNone(_tagViewsList), 0)));

        SetContent(
            Ui.Rows(
                (Ui.Columns((rulesColumn, 36), (scopeColumn, 34), (tagViewsColumn, 30)), 100),
                (Ui.Text(ModelCheckRuleCatalog.ReportOnlyNotice, color: WinFormsColor.DarkSlateGray), 0)),
            Ui.Footer([], [btnRun, btnCancel]));
    }

    private static TableLayoutPanel AllOrNone(CheckedListBox list) =>
        Ui.Line((Ui.Button("All", () => Ui.SetAll(list, _ => true)), 0), (Ui.Button("None", () => Ui.SetAll(list, _ => false)), 0));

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
}
