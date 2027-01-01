using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using AcmvDoc.Dialogs;
using AcmvDoc.Core.ClashCheck;
using AcmvDoc.Core.Export;
using AcmvDoc.Core.ModelCheck;
using WinFormsColor = System.Drawing.Color;

namespace AcmvDoc.ModelCheck.UI;

/// <summary>
/// Interactive ACMV Model Check results dialog:
/// - Coverage banner and per-rule coverage tab FIRST (never says "no issues" when incomplete)
/// - Filter by rule and severity/status; Select in Revit; Zoom in ACMV_ModelCheck (3D)
/// - Local review status workflow (New / Reviewed / Accepted; mandatory reason for Accepted)
/// - Formula-safe CSV export; every button catches errors, shows a message, and keeps the window open.
/// </summary>
public sealed class ModelCheckResultsDialog : ScaledDialog
{
    private readonly ModelCheckReport _report;
    private readonly ModelCheckStatusStore _statusStore;
    private readonly string _currentUserName;
    private readonly string _defaultExportDir;
    private readonly Action<ModelCheckFinding> _onSelectFinding;
    private readonly Action<BoundingBoxMm> _onZoomInCheckView;
    private readonly Action<ModelCheckStatusStore> _onSaveStatusStore;

    private readonly List<ModelCheckFinding> _findingsMutable;
    private readonly ListView _lvCoverage;
    private readonly ListView _lvFindings;
    private readonly ListView _lvGroups;
    private readonly ListView _lvNotChecked;
    private readonly ComboBox _cboFilterRule;
    private readonly ComboBox _cboFilterSeverity;
    private readonly CheckBox _chkNewOnly;
    private readonly ComboBox _cboStatus;
    private readonly TextBox _txtReason;

    public ModelCheckResultsDialog(
        ModelCheckReport report,
        ModelCheckStatusStore statusStore,
        string currentUserName,
        string defaultExportDir,
        Action<ModelCheckFinding> onSelectFinding,
        Action<BoundingBoxMm> onZoomInCheckView,
        Action<ModelCheckStatusStore> onSaveStatusStore)
        : base("ACMV Model Check - Results (Report Only)", new Size(1220, 760), new Size(660, 390))
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(statusStore);

        _report = report;
        _statusStore = statusStore;
        _currentUserName = string.IsNullOrWhiteSpace(currentUserName) ? Environment.UserName : currentUserName.Trim();
        _defaultExportDir = defaultExportDir;
        _onSelectFinding = onSelectFinding;
        _onZoomInCheckView = onZoomInCheckView;
        _onSaveStatusStore = onSaveStatusStore;
        _findingsMutable = report.Findings.ToList();

        var cov = report.Coverage;

        _cboFilterRule = Ui.Choice(170, ["All Rules", .. ModelCheckRuleCatalog.AllRules.Select(r => r.Code)]);
        _cboFilterRule.SelectedIndexChanged += (_, _) => PopulateFindings();
        _cboFilterSeverity = Ui.Choice(140, "All", "Error", "Warning", "Uncertain");
        _cboFilterSeverity.SelectedIndexChanged += (_, _) => PopulateFindings();
        _chkNewOnly = Ui.Check("New only", false);
        _chkNewOnly.CheckedChanged += (_, _) => PopulateFindings();

        var tabs = new TabControl();
        var tabCoverage = new TabPage($"Rule Coverage ({cov.CheckedRulesCount}/{cov.EnabledRulesCount} checked)");
        _lvCoverage = Ui.Table(("Rule", 90), ("Name", 210), ("Status", 92), ("In Scope", 68), ("Checked", 68), ("Not Checked", 84), ("Errors", 60), ("Warnings", 68), ("Uncertain", 70), ("Reasons / Notes", 310));
        tabCoverage.Controls.Add(_lvCoverage);

        var tabFindings = new TabPage($"Findings ({_findingsMutable.Count})");
        _lvFindings = Ui.Table(("Group", 72), ("Rule", 82), ("Severity", 74), ("Status", 72), ("Model", 96), ("ElementId", 82), ("Level", 72), ("Family & Type", 170), ("Measured", 130), ("Message", 250), ("Reviewer / Reason", 140));
        _lvFindings.MultiSelect = true;
        _lvFindings.ItemActivate += (_, _) => ZoomSelectedFinding();
        _lvFindings.SelectedIndexChanged += (_, _) => SyncStatusEditor();
        tabFindings.Controls.Add(_lvFindings);

        var tabGroups = new TabPage($"Groups by Rule + Type ({report.Groups.Count})");
        _lvGroups = Ui.Table(("Group", 80), ("Rule", 96), ("Category", 150), ("Family & Type", 280), ("Worst Severity", 100), ("Count", 70));
        tabGroups.Controls.Add(_lvGroups);

        var tabNotChecked = new TabPage($"Not Checked ({report.NotCheckedItems.Count})");
        _lvNotChecked = Ui.Table(("Reason", 145), ("Rule", 90), ("Model", 160), ("ElementId", 85), ("Category", 125), ("Details", 510));
        tabNotChecked.Controls.Add(_lvNotChecked);

        tabs.TabPages.AddRange([tabCoverage, tabFindings, tabGroups, tabNotChecked]);

        _cboStatus = Ui.Choice(110, "New", "Reviewed", "Accepted");
        _txtReason = new TextBox();
        var statusGroup = Ui.Group(
            "Selected finding status (saved in this Revit project; a reason is required for Accepted)",
            Ui.Line(
                (Ui.Text("Status:"), 0),
                (_cboStatus, 0),
                (Ui.Text("Reason:"), 0),
                (_txtReason, 100),
                (Ui.Button("Save Status", SaveSelectedStatus), 0),
                (Ui.Text($"User: {_currentUserName}", color: WinFormsColor.DimGray), 0)),
            fill: false);

        var btnClose = Ui.CancelButton("Close", DialogResult.OK);
        CancelButton = btnClose;

        SetContent(
            Ui.Rows(
                (BuildSummaryBanner(cov), 0),
                (Ui.Line((Ui.Text("Rule:"), 0), (_cboFilterRule, 0), (Ui.Text("Severity:"), 0), (_cboFilterSeverity, 0), (_chkNewOnly, 0)), 0),
                (tabs, 100),
                (statusGroup, 0)),
            Ui.Footer(
                [Ui.Button("Select in Revit", SelectSelectedFinding), Ui.Button("Zoom in ACMV_ModelCheck (3D)", ZoomSelectedFinding), Ui.Button("Export CSV Report...", ExportCsv)],
                [btnClose]));

        PopulateCoverage();
        PopulateFindings();
        PopulateGroups();
        PopulateNotChecked();
    }

    private static TableLayoutPanel BuildSummaryBanner(ModelCheckCoverageSummary cov)
    {
        var banner = Ui.Rows(
            (Ui.Text(cov.Headline, bold: true, cov.IsFullCoverage ? WinFormsColor.DarkGreen : WinFormsColor.DarkRed), 0),
            (Ui.Text($"Elements: {cov.TotalElementsInScope} | Rules Checked: {cov.CheckedRulesCount}/{cov.EnabledRulesCount} | Errors: {cov.ErrorCount} | Warnings: {cov.WarningCount} | Uncertain: {cov.UncertainCount} | Unloaded links: {cov.UnloadedLinkCount} | Closed worksets: {cov.ClosedWorksetCount}"), 0),
            (Ui.Text($"{ModelCheckCoverageFormatter.FormatExclusionNotice(cov.SkippedDemolishedCount, cov.SkippedNonPrimaryDesignOptionCount)}  {ModelCheckRuleCatalog.ReportOnlyNotice}", color: WinFormsColor.DimGray), 0));
        banner.BackColor = cov.IsFullCoverage ? WinFormsColor.FromArgb(242, 250, 244) : WinFormsColor.FromArgb(255, 246, 232);
        return banner;
    }

    private void PopulateCoverage()
    {
        _lvCoverage.Items.Clear();
        foreach (var rc in _report.Coverage.RuleCoverages)
        {
            var item = new ListViewItem(rc.RuleCode);
            item.SubItems.AddRange([
                rc.RuleName, rc.Status.ToString(),
                rc.ElementsInScope.ToString(CultureInfo.InvariantCulture),
                rc.ElementsChecked.ToString(CultureInfo.InvariantCulture),
                rc.ElementsNotChecked.ToString(CultureInfo.InvariantCulture),
                rc.ErrorCount.ToString(CultureInfo.InvariantCulture),
                rc.WarningCount.ToString(CultureInfo.InvariantCulture),
                rc.UncertainCount.ToString(CultureInfo.InvariantCulture),
                string.Join(" | ", rc.Reasons)
            ]);
            item.ForeColor = rc.Status switch
            {
                RuleCoverageStatus.NotChecked => WinFormsColor.DarkRed,
                RuleCoverageStatus.Partial => Ui.WarningColor,
                RuleCoverageStatus.Disabled => WinFormsColor.Gray,
                _ => WinFormsColor.DarkGreen
            };
            _lvCoverage.Items.Add(item);
        }
    }

    private void PopulateFindings()
    {
        _lvFindings.BeginUpdate();
        _lvFindings.Items.Clear();

        var ruleFilter = _cboFilterRule.SelectedItem?.ToString() ?? "All Rules";
        var sevFilter = _cboFilterSeverity.SelectedItem?.ToString() ?? "All";

        for (var i = 0; i < _findingsMutable.Count; i++)
        {
            var f = _findingsMutable[i];
            if (ruleFilter != "All Rules" && !string.Equals(f.RuleId.ToString(), ruleFilter, StringComparison.OrdinalIgnoreCase)) continue;
            if (sevFilter == "Error" && f.Severity != ModelCheckSeverity.Error) continue;
            if (sevFilter == "Warning" && f.Severity != ModelCheckSeverity.Warning) continue;
            if (sevFilter == "Uncertain" && f.Severity != ModelCheckSeverity.Uncertain) continue;
            if (_chkNewOnly.Checked && f.Status != ModelCheckReviewStatus.New) continue;

            var revText = string.IsNullOrWhiteSpace(f.UpdatedBy) ? f.StatusReason : $"{f.UpdatedBy}: {f.StatusReason}";
            var item = new ListViewItem(f.GroupId) { Tag = i };
            item.SubItems.AddRange([
                f.RuleId.ToString(), f.Severity.ToString(), f.Status.ToString(),
                f.ModelDisplayName, f.ElementId.ToString(CultureInfo.InvariantCulture),
                f.LevelName, f.FamilyAndType, f.MeasuredValue, f.Message, revText
            ]);
            item.ForeColor = f.Severity switch
            {
                ModelCheckSeverity.Error => WinFormsColor.DarkRed,
                ModelCheckSeverity.Warning => Ui.WarningColor,
                ModelCheckSeverity.Uncertain => WinFormsColor.DarkBlue,
                _ => WinFormsColor.Black
            };
            _lvFindings.Items.Add(item);
        }

        _lvFindings.EndUpdate();
    }

    private void PopulateGroups()
    {
        _lvGroups.Items.Clear();
        foreach (var g in _report.Groups)
        {
            var item = new ListViewItem(g.GroupId);
            item.SubItems.AddRange([
                g.RuleId.ToString(), g.CategoryDisplayName, g.FamilyAndType,
                g.WorstSeverity.ToString(), g.Count.ToString(CultureInfo.InvariantCulture)
            ]);
            _lvGroups.Items.Add(item);
        }
    }

    private void PopulateNotChecked()
    {
        _lvNotChecked.Items.Clear();
        foreach (var nc in _report.NotCheckedItems)
        {
            var item = new ListViewItem(ModelCheckCoverageFormatter.FormatReasonName(nc.Reason));
            item.SubItems.AddRange([
                nc.RuleId?.ToString() ?? "Scope", nc.ModelName,
                nc.ElementId > 0 ? nc.ElementId.ToString(CultureInfo.InvariantCulture) : "-",
                nc.Category, nc.Details
            ]);
            _lvNotChecked.Items.Add(item);
        }
    }

    private void SyncStatusEditor()
    {
        if (_lvFindings.SelectedItems.Count == 0 || _lvFindings.SelectedItems[0].Tag is not int idx)
            return;

        var f = _findingsMutable[idx];
        _cboStatus.SelectedItem = f.Status.ToString();
        _txtReason.Text = f.StatusReason;
    }

    private void SaveSelectedStatus()
    {
        if (_lvFindings.SelectedItems.Count == 0)
        {
            MessageBox.Show(this, "Select a finding row in the Findings tab first.", "ACMV Model Check", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var statusStr = _cboStatus.SelectedItem?.ToString() ?? "New";
        var newStatus = Enum.Parse<ModelCheckReviewStatus>(statusStr);
        var reason = _txtReason.Text.Trim();

        var (ok, err) = ModelCheckStatusManager.ValidateStatusUpdate(newStatus, reason, _currentUserName);
        if (!ok)
        {
            MessageBox.Show(this, err, "ACMV Model Check - Reason Required", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var nowUtc = DateTimeOffset.UtcNow;
        var rows = _lvFindings.SelectedItems.Cast<ListViewItem>().ToArray();
        var findings = rows.Select(row => _findingsMutable[(int)row.Tag!]);
        if (!TryRun("save the status", () => ModelCheckStatusManager.SaveStatuses(
            _statusStore, findings, newStatus, _currentUserName, reason, nowUtc, _onSaveStatusStore)))
            return;

        // Keep the existing items so selection and scroll position survive the edit.
        foreach (var row in rows)
        {
            var index = (int)row.Tag!;
            _findingsMutable[index] = _findingsMutable[index] with
            {
                Status = newStatus, StatusResetDueToChange = false,
                UpdatedBy = _currentUserName, UpdatedAtUtc = nowUtc, StatusReason = reason
            };
            if (_chkNewOnly.Checked && newStatus != ModelCheckReviewStatus.New)
                row.Remove();
            else
            {
                row.SubItems[3].Text = newStatus.ToString();
                row.SubItems[10].Text = $"{_currentUserName}: {reason}";
            }
        }
    }

    private void SelectSelectedFinding()
    {
        if (_lvFindings.SelectedItems.Count == 0 || _lvFindings.SelectedItems[0].Tag is not int idx)
        {
            MessageBox.Show(this, "Select a finding row in the Findings tab first.", "ACMV Model Check", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        TryRun("select the element in Revit", () => _onSelectFinding(_findingsMutable[idx]));
    }

    private void ZoomSelectedFinding()
    {
        if (_lvFindings.SelectedItems.Count == 0 || _lvFindings.SelectedItems[0].Tag is not int idx)
        {
            MessageBox.Show(this, "Select a finding row in the Findings tab first.", "ACMV Model Check", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var box = _findingsMutable[idx].RegionBoxMm;
        if (box is null)
        {
            MessageBox.Show(this, "This finding has no 3D bounding box to zoom to.", "ACMV Model Check", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        TryRun("zoom in ACMV_ModelCheck", () => _onZoomInCheckView(box));
    }

    private void ExportCsv()
    {
        using var sfd = new SaveFileDialog
        {
            Title = "Export ACMV Model Check CSV Report",
            Filter = "CSV files (*.csv)|*.csv|All files (*.*)|*.*",
            InitialDirectory = ExportFolder.NearestExisting(_defaultExportDir) ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            FileName = $"ACMV_ModelCheck_{DateTimeOffset.Now.ToOffset(TimeSpan.FromHours(8)):yyyyMMdd_HHmmss}.csv"
        };

        if (sfd.ShowDialog(this) != DialogResult.OK)
            return;

        var updatedReport = _report with { Findings = _findingsMutable };
        if (!TryRun("write the CSV report (close the file if open in Excel)", () => ModelCheckCsvWriter.WriteCsv(sfd.FileName, updatedReport)))
            return;

        MessageBox.Show(this, $"Saved model check report:\n{sfd.FileName}", "ACMV Model Check", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    /// <summary>A failing button shows a clear message and keeps the results window open.</summary>
    private bool TryRun(string action, Action run)
    {
        try
        {
            run();
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not {action}:\n{ex.Message}", "ACMV Model Check", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }
}
