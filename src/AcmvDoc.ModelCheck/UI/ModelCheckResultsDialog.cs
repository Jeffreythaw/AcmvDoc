using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using AcmvDoc.Core.ClashCheck;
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
public sealed class ModelCheckResultsDialog : System.Windows.Forms.Form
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

        Text = "ACMV Model Check - Results (Report Only)";
        Width = 1180;
        Height = 720;
        MinimumSize = new Size(980, 600);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.Sizable;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.0f);
        BackColor = WinFormsColor.White;

        var cov = report.Coverage;
        var pnlSummary = BuildSummaryBanner(cov);

        var lblRuleFilter = new Label { Text = "Rule:", Left = 12, Top = 104, Width = 38 };
        _cboFilterRule = new ComboBox { Left = 52, Top = 100, Width = 170, DropDownStyle = ComboBoxStyle.DropDownList };
        _cboFilterRule.Items.Add("All Rules");
        foreach (var r in ModelCheckRuleCatalog.AllRules)
            _cboFilterRule.Items.Add(r.Code);
        _cboFilterRule.SelectedIndex = 0;
        _cboFilterRule.SelectedIndexChanged += (_, _) => PopulateFindings();

        var lblSevFilter = new Label { Text = "Severity / Status:", Left = 236, Top = 104, Width = 102 };
        _cboFilterSeverity = new ComboBox { Left = 340, Top = 100, Width = 140, DropDownStyle = ComboBoxStyle.DropDownList };
        _cboFilterSeverity.Items.AddRange(["All", "Error", "Warning", "Uncertain", "New Only"]);
        _cboFilterSeverity.SelectedIndex = 0;
        _cboFilterSeverity.SelectedIndexChanged += (_, _) => PopulateFindings();

        var tabs = new TabControl
        {
            Left = 12, Top = 132, Width = 1140, Height = 426,
            Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
        };

        var tabCoverage = new TabPage($"Rule Coverage ({cov.CheckedRulesCount}/{cov.EnabledRulesCount} checked)");
        _lvCoverage = CreateListView(("Rule", 90), ("Name", 210), ("Status", 92), ("In Scope", 68), ("Checked", 68), ("Not Checked", 84), ("Errors", 60), ("Warnings", 68), ("Uncertain", 70), ("Reasons / Notes", 310));
        tabCoverage.Controls.Add(_lvCoverage);

        var tabFindings = new TabPage($"Findings ({_findingsMutable.Count})");
        _lvFindings = CreateListView(("Group", 72), ("Rule", 82), ("Severity", 74), ("Status", 72), ("Model", 96), ("ElementId", 82), ("Level", 72), ("Family & Type", 170), ("Measured", 130), ("Message", 250), ("Reviewer / Reason", 140));
        _lvFindings.ItemActivate += (_, _) => ZoomSelectedFinding();
        _lvFindings.SelectedIndexChanged += (_, _) => SyncStatusEditor();
        tabFindings.Controls.Add(_lvFindings);

        var tabGroups = new TabPage($"Groups by Rule + Type ({report.Groups.Count})");
        _lvGroups = CreateListView(("Group", 80), ("Rule", 96), ("Category", 150), ("Family & Type", 280), ("Worst Severity", 100), ("Count", 70));
        tabGroups.Controls.Add(_lvGroups);

        var tabNotChecked = new TabPage($"Not Checked ({report.NotCheckedItems.Count})");
        _lvNotChecked = CreateListView(("Reason", 145), ("Rule", 90), ("Model", 160), ("ElementId", 85), ("Category", 125), ("Details", 510));
        tabNotChecked.Controls.Add(_lvNotChecked);

        tabs.TabPages.AddRange([tabCoverage, tabFindings, tabGroups, tabNotChecked]);

        var grpStatus = new GroupBox
        {
            Text = "Selected Finding Status (stored locally in ProjectInformation Extensible Storage; Reason mandatory for Accepted)",
            Left = 12, Top = 564, Width = 1140, Height = 62,
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
        };

        var lblSt = new Label { Text = "Status:", Left = 10, Top = 24, Width = 48 };
        _cboStatus = new ComboBox { Left = 60, Top = 20, Width = 110, DropDownStyle = ComboBoxStyle.DropDownList };
        _cboStatus.Items.AddRange(["New", "Reviewed", "Accepted"]);
        _cboStatus.SelectedIndex = 0;

        var lblReason = new Label { Text = "Reason:", Left = 182, Top = 24, Width = 54 };
        _txtReason = new TextBox { Left = 238, Top = 20, Width = 576, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };

        var btnSaveStatus = new Button { Text = "Save Status", Left = 826, Top = 19, Width = 116, Height = 26, Anchor = AnchorStyles.Top | AnchorStyles.Right };
        btnSaveStatus.Click += (_, _) => SaveSelectedStatus();

        var lblUser = new Label { Text = $"User: {_currentUserName}", Left = 954, Top = 24, Width = 176, ForeColor = WinFormsColor.DimGray, Anchor = AnchorStyles.Top | AnchorStyles.Right };
        grpStatus.Controls.AddRange([lblSt, _cboStatus, lblReason, _txtReason, btnSaveStatus, lblUser]);

        var btnSelect = new Button { Text = "Select in Revit", Left = 12, Top = 634, Width = 132, Height = 32, Anchor = AnchorStyles.Bottom | AnchorStyles.Left };
        btnSelect.Click += (_, _) => SelectSelectedFinding();

        var btnZoom = new Button { Text = "Zoom in ACMV_ModelCheck (3D)", Left = 154, Top = 634, Width = 210, Height = 32, Anchor = AnchorStyles.Bottom | AnchorStyles.Left };
        btnZoom.Click += (_, _) => ZoomSelectedFinding();

        var btnExportCsv = new Button { Text = "Export CSV Report...", Left = 374, Top = 634, Width = 160, Height = 32, Anchor = AnchorStyles.Bottom | AnchorStyles.Left };
        btnExportCsv.Click += (_, _) => ExportCsv();

        var btnClose = new Button { Text = "Close", Left = 1058, Top = 634, Width = 94, Height = 32, DialogResult = DialogResult.OK, Anchor = AnchorStyles.Bottom | AnchorStyles.Right };

        Controls.AddRange([pnlSummary, lblRuleFilter, _cboFilterRule, lblSevFilter, _cboFilterSeverity, tabs, grpStatus, btnSelect, btnZoom, btnExportCsv, btnClose]);

        PopulateCoverage();
        PopulateFindings();
        PopulateGroups();
        PopulateNotChecked();
    }

    private static Panel BuildSummaryBanner(ModelCheckCoverageSummary cov)
    {
        var pnl = new Panel
        {
            Left = 12, Top = 10, Width = 1140, Height = 84, BorderStyle = BorderStyle.FixedSingle,
            BackColor = cov.IsFullCoverage ? WinFormsColor.FromArgb(242, 250, 244) : WinFormsColor.FromArgb(255, 246, 232),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
        };

        var lblHeadline = new Label
        {
            Text = cov.Headline, Left = 10, Top = 6, Width = 1116, Height = 22,
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
            ForeColor = cov.IsFullCoverage ? WinFormsColor.DarkGreen : WinFormsColor.DarkRed,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
        };

        var lblStats = new Label
        {
            Text = $"Elements: {cov.TotalElementsInScope} | Rules Checked: {cov.CheckedRulesCount}/{cov.EnabledRulesCount} | Errors: {cov.ErrorCount} | Warnings: {cov.WarningCount} | Uncertain: {cov.UncertainCount} | Unloaded links: {cov.UnloadedLinkCount} | Closed worksets: {cov.ClosedWorksetCount}",
            Left = 10, Top = 30, Width = 1116, Height = 18,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
        };

        var lblExcl = new Label
        {
            Text = $"{ModelCheckCoverageFormatter.FormatExclusionNotice(cov.SkippedDemolishedCount, cov.SkippedNonPrimaryDesignOptionCount)}  {ModelCheckRuleCatalog.ReportOnlyNotice}",
            Left = 10, Top = 52, Width = 1116, Height = 26, ForeColor = WinFormsColor.DimGray, Font = new Font("Segoe UI", 8.0f),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
        };

        pnl.Controls.AddRange([lblHeadline, lblStats, lblExcl]);
        return pnl;
    }

    private static ListView CreateListView(params (string Header, int Width)[] cols)
    {
        var lv = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true, MultiSelect = false };
        foreach (var (header, width) in cols)
            lv.Columns.Add(header, width);
        return lv;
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
                RuleCoverageStatus.Partial => WinFormsColor.DarkOrange,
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
            if (sevFilter == "New Only" && f.Status != ModelCheckReviewStatus.New) continue;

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
                ModelCheckSeverity.Warning => WinFormsColor.DarkOrange,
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
        if (_lvFindings.SelectedItems.Count == 0 || _lvFindings.SelectedItems[0].Tag is not int idx)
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
        var current = _findingsMutable[idx];
        ModelCheckStatusManager.UpsertStatus(_statusStore, current, newStatus, _currentUserName, reason, nowUtc);
        if (!TryRun("save the status", () => _onSaveStatusStore(_statusStore)))
            return;

        _findingsMutable[idx] = current with
        {
            Status = newStatus, StatusResetDueToChange = false,
            UpdatedBy = _currentUserName, UpdatedAtUtc = nowUtc, StatusReason = reason
        };
        PopulateFindings();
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
            InitialDirectory = Directory.Exists(_defaultExportDir) ? _defaultExportDir : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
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
