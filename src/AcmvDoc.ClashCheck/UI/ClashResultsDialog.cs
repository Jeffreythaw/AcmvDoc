using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using AcmvDoc.Dialogs;
using AcmvDoc.Core.ClashCheck;
using AcmvDoc.Core.Export;
using WinFormsColor = System.Drawing.Color;

namespace AcmvDoc.ClashCheck.UI;

/// <summary>
/// Interactive clash results window displaying:
/// - Top coverage banner (Total / Checked / Not Checked + reasons; never claims "0 clash" when incomplete)
/// - Model-vs-site limitation notice
/// - Grouped clashes tab, Separated Duplicates tab, and Not Checked register tab
/// - Click/double-click zoom in dedicated 3D view ACMV_Clash (without touching user views)
/// - Status workflow (New / Reviewed / Accepted with mandatory Reason for Accepted) saved locally in project
/// - Formula-safe CSV export.
/// </summary>
public sealed class ClashResultsDialog : ScaledDialog
{
    private readonly ClashCheckReport _report;
    private readonly ClashStatusStore _statusStore;
    private readonly string _currentUserName;
    private readonly string _defaultExportDir;
    private readonly Action<BoundingBoxMm, ClashElementSnapshot[], ClashElementSnapshot[]> _onZoomInClashView;
    private readonly Action<ClashStatusStore> _onSaveStatusStore;

    private readonly Action<Action> _request;
    private readonly Label _message = Ui.Text("", color: WinFormsColor.DarkBlue);
    public void ShowMessage(string text) => _message.Text = text;

    private readonly List<ClashFinding> _findingsMutable;
    private readonly ListView _lvClashes;
    private readonly ListView _lvDuplicates;
    private readonly ListView _lvNotChecked;
    private readonly ComboBox _cboFilterKind;
    private readonly CheckBox _chkNewOnly;
    private readonly ComboBox _cboStatus;
    private readonly TextBox _txtReason;

    public ClashResultsDialog(
        ClashCheckReport report,
        ClashStatusStore statusStore,
        string currentUserName,
        string defaultExportDir,
        Action<BoundingBoxMm, ClashElementSnapshot[], ClashElementSnapshot[]> onZoomInClashView,
        Action<ClashStatusStore> onSaveStatusStore, Action<Action> request)
        : base("ACMV Clash Check - Results", new Size(1180, 740), new Size(640, 380))
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(statusStore);

        _request = request;
        _report = report;
        _statusStore = statusStore;
        _currentUserName = string.IsNullOrWhiteSpace(currentUserName) ? Environment.UserName : currentUserName.Trim();
        _defaultExportDir = defaultExportDir;
        _onZoomInClashView = onZoomInClashView;
        _onSaveStatusStore = onSaveStatusStore;
        _findingsMutable = report.Findings.ToList();

        var coverage = report.Coverage;
        var summary = Ui.Rows(
            (Ui.Text($"{coverage.ConfirmedCount} real clashes, {coverage.ClearanceCount} too close, {coverage.UncertainCount} to check by eye" +
                (coverage.IsFullCoverage ? "" : " — incomplete check"), bold: true), 0),
            (Ui.Text(coverage.Headline, bold: true, coverage.IsFullCoverage ? WinFormsColor.DarkGreen : WinFormsColor.DarkRed), 0),
            (Ui.Text($"Total in scope: {coverage.TotalElementsInScope} | Checked: {coverage.CheckedElementsCount} ({report.BoundsOnlyCount} by boxes only) | Not Checked elements: {coverage.NotCheckedElementsCount} | Unloaded links: {coverage.UnloadedLinkCount} | Closed worksets: {coverage.ClosedWorksetCount} | Reasons: {ClashCoverageFormatter.FormatReasonBreakdown(coverage.NotCheckedByReason)}"), 0),
            (Ui.Text($"{report.Options.ScopeDescription} | Other services left out of Side A: {report.ExcludedSideACount}"), 0),
            (Ui.Text(ClashCategoryCatalog.ModelLimitationNotice, color: WinFormsColor.DimGray), 0));
        summary.BackColor = coverage.IsFullCoverage ? WinFormsColor.FromArgb(242, 250, 244) : WinFormsColor.FromArgb(255, 246, 232);

        _cboFilterKind = Ui.Choice(150, "All", "Confirmed", "Clearance", "Uncertain", "Opening / sleeve?");
        _cboFilterKind.SelectedIndexChanged += (_, _) => PopulateClashList();
        _chkNewOnly = Ui.Check("New only", false);
        _chkNewOnly.CheckedChanged += (_, _) => PopulateClashList();

        var tabs = new TabControl();
        var tabClashes = new TabPage($"Clashes ({_findingsMutable.Count} in {report.Groups.Count} groups)");
        _lvClashes = Ui.Table(("Group", 72), ("Result", 78), ("Status", 72), ("Level", 72), ("Grid", 76), ("Element A (Id / Link / Size)", 200), ("Element B (Id / Link / Size)", 200), ("Overlap / Shortfall", 125), ("Reviewer / Reason", 160), ("Notes", 240));
        _lvClashes.MultiSelect = true;
        _lvClashes.ItemActivate += (_, _) => ZoomSelectedClash();
        _lvClashes.SelectedIndexChanged += (_, _) => SyncStatusEditor();
        tabClashes.Controls.Add(_lvClashes);

        var tabDuplicates = new TabPage($"Duplicates ({report.Duplicates.Count})");
        _lvDuplicates = Ui.Table(("Level", 80), ("Grid", 80), ("Category", 130), ("Size", 90), ("Element A", 180), ("Element B", 180), ("Offset (mm)", 85), ("Details", 260));
        _lvDuplicates.ItemActivate += (_, _) => ZoomSelectedDuplicate();
        tabDuplicates.Controls.Add(_lvDuplicates);

        var tabNotChecked = new TabPage($"Not Checked ({report.NotCheckedItems.Count})");
        _lvNotChecked = Ui.Table(("Reason", 140), ("Model", 180), ("ElementId", 90), ("Category", 130), ("Details", 520));
        tabNotChecked.Controls.Add(_lvNotChecked);

        var tabGroups = new TabPage($"Groups ({report.Groups.Count})");
        var groups = Ui.Table(("Group", 90), ("Count", 70), ("Level", 100), ("Grid", 110), ("What against what", 600));
        foreach (var group in report.Groups)
            groups.Items.Add(new ListViewItem(new[] { group.GroupId, group.Findings.Count.ToString(),
                group.LevelName, group.GridLocation, group.CauseSummary }) { Tag = group });
        void ZoomGroup()
        {
            if (groups.SelectedItems.Count == 0) { ShowMessage("Select a group first."); return; }
            var members = ((ClashGroup)groups.SelectedItems[0].Tag!).Findings;
            Zoom(members.Select(f => f.ClashBoxMm).Aggregate((a, b) => a.Union(b)),
                members.Select(f => f.ElementA).ToArray(), members.Select(f => f.ElementB).ToArray());
        }
        groups.ItemActivate += (_, _) => ZoomGroup();
        tabGroups.Controls.Add(groups);
        tabs.TabPages.AddRange([tabClashes, tabGroups, tabDuplicates, tabNotChecked]);
        foreach (var table in new[] { _lvClashes, groups, _lvDuplicates, _lvNotChecked })
            EnableSorting(table);

        _cboStatus = Ui.Choice(110, "New", "Reviewed", "Accepted");
        _txtReason = new TextBox();
        var statusGroup = Ui.Group(
            "Selected clash status (saved in this Revit project; a reason is required for Accepted)",
            Ui.Line(
                (Ui.Text("Status:"), 0),
                (_cboStatus, 0),
                (Ui.Text("Reason:"), 0),
                (_txtReason, 100),
                (Ui.Button("Save Status", SaveSelectedStatus), 0),
                (Ui.Text($"User: {_currentUserName}", color: WinFormsColor.DimGray), 0)),
            fill: false);

        tabs.SelectedIndexChanged += (_, _) => statusGroup.Enabled = tabs.SelectedTab == tabClashes;
        var btnZoom = Ui.Button("Zoom in ACMV_Clash (3D)", () =>
        {
            if (tabs.SelectedTab == tabGroups) ZoomGroup();
            else if (tabs.SelectedTab == tabDuplicates)
                ZoomSelectedDuplicate();
            else if (tabs.SelectedTab == tabClashes)
                ZoomSelectedClash();
            else
                MessageBox.Show(this, "Choose a row on the Clashes, Groups or Duplicates tab first.", "ACMV Clash Check");
        });
        var btnClose = Ui.CancelButton("Close", DialogResult.OK);
        btnClose.Click += (_, _) => Close();
        CancelButton = btnClose;

        SetContent(
            Ui.Rows(
                (summary, 0),
                (_message, 0),
                (Ui.Line((Ui.Text("Filter Clashes:"), 0), (_cboFilterKind, 0), (_chkNewOnly, 0)), 0),
                (tabs, 100),
                (statusGroup, 0)),
            Ui.Footer([btnZoom, Ui.Button("Export CSV Report...", ExportCsv)], [btnClose]));

        PopulateClashList();
        PopulateDuplicates();
        PopulateNotChecked();
    }

    private void PopulateClashList()
    {
        _lvClashes.BeginUpdate();
        _lvClashes.Items.Clear();

        var filter = _cboFilterKind.SelectedItem?.ToString() ?? "All";

        for (var i = 0; i < _findingsMutable.Count; i++)
        {
            var f = _findingsMutable[i];
            if (filter == "Opening / sleeve?" && !f.Notes.Contains(filter, StringComparison.Ordinal)) continue;
            if (filter == "Confirmed" && f.ResultKind != ClashResultKind.Confirmed) continue;
            if (filter == "Clearance" && f.ResultKind != ClashResultKind.Clearance) continue;
            if (filter == "Uncertain" && f.ResultKind != ClashResultKind.Uncertain) continue;
            if (_chkNewOnly.Checked && f.Status != ClashReviewStatus.New) continue;

            var item = new ListViewItem(f.GroupId) { Tag = i };
            item.SubItems.Add(f.ResultKind.ToString());
            item.SubItems.Add(f.Status.ToString());
            item.SubItems.Add(f.LevelName);
            item.SubItems.Add(f.GridLocation);
            item.SubItems.Add($"{f.ElementA.ElementId} [{f.ElementA.ModelDisplayName}] {f.ElementA.CategoryDisplayName} {f.ElementA.SizeDisplay}".Trim());
            item.SubItems.Add($"{f.ElementB.ElementId} [{f.ElementB.ModelDisplayName}] {f.ElementB.CategoryDisplayName} {f.ElementB.SizeDisplay}".Trim());

            var distText = f.PenetrationMm > 0
                ? $"Overlap {f.PenetrationMm:0.0} mm"
                : $"Short {f.ClearanceShortfallMm:0.0} mm (gap {f.SurfaceGapMm:0.0} mm)";
            item.SubItems.Add(distText);

            var revText = string.IsNullOrWhiteSpace(f.UpdatedBy)
                ? f.StatusReason
                : $"{f.UpdatedBy}: {f.StatusReason}";
            item.SubItems.Add(revText);
            item.SubItems.Add(f.Notes);

            item.ForeColor = f.ResultKind switch
            {
                ClashResultKind.Confirmed => WinFormsColor.DarkRed,
                ClashResultKind.Clearance => Ui.WarningColor,
                ClashResultKind.Uncertain => WinFormsColor.DarkBlue,
                _ => WinFormsColor.Black
            };

            _lvClashes.Items.Add(item);
        }

        _lvClashes.EndUpdate();
    }

    private void PopulateDuplicates()
    {
        _lvDuplicates.Items.Clear();
        foreach (var d in _report.Duplicates)
        {
            var item = new ListViewItem(d.LevelName) { Tag = d };
            item.SubItems.Add(d.GridLocation);
            item.SubItems.Add(d.CategoryDisplayName);
            item.SubItems.Add(d.SizeDisplay);
            item.SubItems.Add($"{d.ElementA.ElementId} [{d.ElementA.ModelDisplayName}]");
            item.SubItems.Add($"{d.ElementB.ElementId} [{d.ElementB.ModelDisplayName}]");
            item.SubItems.Add(d.CenterOffsetMm.ToString("0.0", CultureInfo.InvariantCulture));
            item.SubItems.Add(d.Details);
            _lvDuplicates.Items.Add(item);
        }
    }

    private void PopulateNotChecked()
    {
        _lvNotChecked.Items.Clear();
        foreach (var nc in _report.NotCheckedItems)
        {
            var item = new ListViewItem(ClashCoverageFormatter.FormatReasonName(nc.Reason));
            item.SubItems.Add(nc.ModelName);
            item.SubItems.Add(nc.ElementId > 0 ? nc.ElementId.ToString(CultureInfo.InvariantCulture) : "-");
            item.SubItems.Add(nc.Category);
            item.SubItems.Add(nc.Details);
            _lvNotChecked.Items.Add(item);
        }
    }

    private void SyncStatusEditor()
    {
        if (_lvClashes.SelectedItems.Count == 0 || _lvClashes.SelectedItems[0].Tag is not int idx)
            return;

        var f = _findingsMutable[idx];
        _cboStatus.SelectedItem = f.Status.ToString();
        _txtReason.Text = f.StatusReason;
    }

    private void SaveSelectedStatus()
    {
        if (_lvClashes.SelectedItems.Count == 0)
        {
            MessageBox.Show(this, "Select a clash row first.", "ACMV Clash Check", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var statusStr = _cboStatus.SelectedItem?.ToString() ?? "New";
        var newStatus = Enum.Parse<ClashReviewStatus>(statusStr);
        var reason = _txtReason.Text.Trim();

        var (ok, err) = ClashStatusManager.ValidateStatusUpdate(newStatus, reason, _currentUserName);
        if (!ok)
        {
            MessageBox.Show(this, err, "ACMV Clash Check - Reason Required", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var nowUtc = DateTimeOffset.UtcNow;
        var rows = _lvClashes.SelectedItems.Cast<ListViewItem>().ToArray();
        var findings = rows.Select(row => _findingsMutable[(int)row.Tag!]).ToArray();
        _request(() =>
        {
            ClashStatusManager.SaveStatuses(_statusStore, findings, newStatus, _currentUserName, reason, nowUtc, _onSaveStatusStore);
            // Keep the existing items so selection and scroll position survive the edit.
            foreach (var row in rows)
            {
                var index = (int)row.Tag!;
                _findingsMutable[index] = _findingsMutable[index] with
                {
                    Status = newStatus, StatusResetDueToChange = false,
                    UpdatedBy = _currentUserName, UpdatedAtUtc = nowUtc, StatusReason = reason
                };
                if (_chkNewOnly.Checked && newStatus != ClashReviewStatus.New)
                    row.Remove();
                else
                {
                    row.SubItems[2].Text = newStatus.ToString();
                    row.SubItems[8].Text = $"{_currentUserName}: {reason}";
                }
            }
            ShowMessage($"Saved {rows.Length} status changes.");
        });
    }

    private static void EnableSorting(ListView table)
    {
        int last = -1, direction = 1;
        table.ColumnClick += (_, e) =>
        {
            direction = last == e.Column ? -direction : 1;
            last = e.Column;
            table.ListViewItemSorter = Comparer<ListViewItem>.Create((a, b) =>
            {
                string x = a.SubItems[last].Text, y = b.SubItems[last].Text;
                return direction * (double.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
                    && double.TryParse(y, NumberStyles.Float, CultureInfo.InvariantCulture, out var m)
                    ? n.CompareTo(m) : StringComparer.OrdinalIgnoreCase.Compare(x, y));
            });
        };
    }

    private void Zoom(BoundingBoxMm region, ClashElementSnapshot[] a, ClashElementSnapshot[] b) =>
        _request(() => _onZoomInClashView(region, a, b));

    private void ZoomSelectedClash()
    {
        if (_lvClashes.SelectedItems.Count == 0 || _lvClashes.SelectedItems[0].Tag is not int idx)
        {
            MessageBox.Show(this, "Select a clash row first.", "ACMV Clash Check");
            return;
        }

        var f = _findingsMutable[idx];
        Zoom(f.ClashBoxMm, [f.ElementA], [f.ElementB]);
    }

    private void ZoomSelectedDuplicate()
    {
        if (_lvDuplicates.SelectedItems.Count == 0 || _lvDuplicates.SelectedItems[0].Tag is not ClashDuplicateFinding dup)
        {
            MessageBox.Show(this, "Select a duplicate row first.", "ACMV Clash Check");
            return;
        }

        Zoom(dup.RegionBoxMm, [dup.ElementA], [dup.ElementB]);
    }

    /// <summary>A failed action must not close the window and lose the results of a long check.</summary>
    private bool TryRun(string action, Action run)
    {
        try
        {
            run();
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not {action}:\n{ex.Message}", "ACMV Clash Check", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    private void ExportCsv()
    {
        using var sfd = new SaveFileDialog
        {
            Title = "Export ACMV Clash Check CSV Report",
            Filter = "CSV files (*.csv)|*.csv|All files (*.*)|*.*",
            InitialDirectory = ExportFolder.NearestExisting(_defaultExportDir) ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            FileName = $"ACMV_ClashCheck_{DateTimeOffset.Now.ToOffset(TimeSpan.FromHours(8)):yyyyMMdd_HHmmss}.csv"
        };

        if (sfd.ShowDialog(this) != DialogResult.OK)
            return;

        var updatedReport = _report with { Findings = _findingsMutable };
        if (!TryRun("write the CSV (close the file if it is open in Excel)", () => ClashCsvWriter.WriteCsv(sfd.FileName, updatedReport)))
            return;
        MessageBox.Show(this, $"Saved clash check report:\n{sfd.FileName}", "ACMV Clash Check", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }
}
