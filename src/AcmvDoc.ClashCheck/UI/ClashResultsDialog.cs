using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using AcmvDoc.Core.ClashCheck;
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
public sealed class ClashResultsDialog : System.Windows.Forms.Form
{
    private readonly ClashCheckReport _report;
    private readonly ClashStatusStore _statusStore;
    private readonly string _currentUserName;
    private readonly string _defaultExportDir;
    private readonly Action<BoundingBoxMm> _onZoomInClashView;
    private readonly Action<ClashStatusStore> _onSaveStatusStore;

    private readonly List<ClashFinding> _findingsMutable;
    private readonly ListView _lvClashes;
    private readonly ListView _lvDuplicates;
    private readonly ListView _lvNotChecked;
    private readonly ComboBox _cboFilterKind;
    private readonly ComboBox _cboStatus;
    private readonly TextBox _txtReason;

    public ClashResultsDialog(
        ClashCheckReport report,
        ClashStatusStore statusStore,
        string currentUserName,
        string defaultExportDir,
        Action<BoundingBoxMm> onZoomInClashView,
        Action<ClashStatusStore> onSaveStatusStore)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(statusStore);

        _report = report;
        _statusStore = statusStore;
        _currentUserName = string.IsNullOrWhiteSpace(currentUserName) ? Environment.UserName : currentUserName.Trim();
        _defaultExportDir = defaultExportDir;
        _onZoomInClashView = onZoomInClashView;
        _onSaveStatusStore = onSaveStatusStore;
        _findingsMutable = report.Findings.ToList();

        Text = "ACMV Clash Check - Results";
        Width = 1140;
        Height = 700;
        MinimumSize = new Size(960, 580);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.Sizable;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.0f);
        BackColor = WinFormsColor.White;

        // Top coverage summary banner
        var pnlSummary = new Panel
        {
            Left = 12,
            Top = 10,
            Width = 1100,
            Height = 78,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = report.Coverage.IsFullCoverage ? WinFormsColor.FromArgb(242, 250, 244) : WinFormsColor.FromArgb(255, 246, 232),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
        };

        var lblHeadline = new Label
        {
            Text = report.Coverage.Headline,
            Left = 10,
            Top = 6,
            Width = 1076,
            Height = 24,
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
            ForeColor = report.Coverage.IsFullCoverage ? WinFormsColor.DarkGreen : WinFormsColor.DarkRed,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
        };

        var lblStats = new Label
        {
            Text = $"Total in scope: {report.Coverage.TotalElementsInScope} | Checked: {report.Coverage.CheckedElementsCount} | Not Checked elements: {report.Coverage.NotCheckedElementsCount} | Unloaded links: {report.Coverage.UnloadedLinkCount} | Closed worksets: {report.Coverage.ClosedWorksetCount} | Reasons: {ClashCoverageFormatter.FormatReasonBreakdown(report.Coverage.NotCheckedByReason)}",
            Left = 10,
            Top = 32,
            Width = 1076,
            Height = 18,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
        };

        var lblLimit = new Label
        {
            Text = ClashCategoryCatalog.ModelLimitationNotice,
            Left = 10,
            Top = 52,
            Width = 1076,
            Height = 20,
            ForeColor = WinFormsColor.DimGray,
            Font = new Font("Segoe UI", 8.0f),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
        };

        pnlSummary.Controls.AddRange([lblHeadline, lblStats, lblLimit]);

        // Filter bar
        var lblFilter = new Label { Text = "Filter Clashes:", Left = 12, Top = 98, Width = 88 };
        _cboFilterKind = new ComboBox
        {
            Left = 102,
            Top = 94,
            Width = 150,
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        _cboFilterKind.Items.AddRange(["All", "Confirmed", "Clearance", "Uncertain", "New Only"]);
        _cboFilterKind.SelectedIndex = 0;
        _cboFilterKind.SelectedIndexChanged += (_, _) => PopulateClashList();

        // Tab control
        var tabs = new TabControl
        {
            Left = 12,
            Top = 124,
            Width = 1100,
            Height = 420,
            Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
        };

        var tabClashes = new TabPage($"Clashes ({_findingsMutable.Count} in {report.Groups.Count} groups)");
        _lvClashes = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            GridLines = true,
            MultiSelect = false
        };
        _lvClashes.Columns.Add("Group", 72);
        _lvClashes.Columns.Add("Result", 78);
        _lvClashes.Columns.Add("Status", 72);
        _lvClashes.Columns.Add("Level", 72);
        _lvClashes.Columns.Add("Grid", 76);
        _lvClashes.Columns.Add("Element A (Id / Link / Size)", 200);
        _lvClashes.Columns.Add("Element B (Id / Link / Size)", 200);
        _lvClashes.Columns.Add("Overlap / Shortfall", 120);
        _lvClashes.Columns.Add("Reviewer / Reason", 160);
        _lvClashes.Columns.Add("Notes", 240);
        _lvClashes.ItemActivate += (_, _) => ZoomSelectedClash();
        _lvClashes.SelectedIndexChanged += (_, _) => SyncStatusEditor();
        tabClashes.Controls.Add(_lvClashes);

        var tabDuplicates = new TabPage($"Duplicates ({report.Duplicates.Count})");
        _lvDuplicates = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            GridLines = true,
            MultiSelect = false
        };
        _lvDuplicates.Columns.Add("Level", 80);
        _lvDuplicates.Columns.Add("Grid", 80);
        _lvDuplicates.Columns.Add("Category", 130);
        _lvDuplicates.Columns.Add("Size", 90);
        _lvDuplicates.Columns.Add("Element A", 180);
        _lvDuplicates.Columns.Add("Element B", 180);
        _lvDuplicates.Columns.Add("Offset (mm)", 85);
        _lvDuplicates.Columns.Add("Details", 260);
        _lvDuplicates.ItemActivate += (_, _) => ZoomSelectedDuplicate();
        tabDuplicates.Controls.Add(_lvDuplicates);

        var tabNotChecked = new TabPage($"Not Checked ({report.NotCheckedItems.Count})");
        _lvNotChecked = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            GridLines = true,
            MultiSelect = false
        };
        _lvNotChecked.Columns.Add("Reason", 140);
        _lvNotChecked.Columns.Add("Model", 180);
        _lvNotChecked.Columns.Add("ElementId", 90);
        _lvNotChecked.Columns.Add("Category", 130);
        _lvNotChecked.Columns.Add("Details", 520);
        tabNotChecked.Controls.Add(_lvNotChecked);

        tabs.TabPages.AddRange([tabClashes, tabDuplicates, tabNotChecked]);

        // Status editor bar (saved strictly in local project Extensible Storage)
        var grpStatus = new GroupBox
        {
            Text = "Selected Clash Status (stored locally in this Revit project only; Reason mandatory for Accepted)",
            Left = 12,
            Top = 550,
            Width = 1100,
            Height = 62,
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
        };

        var lblSt = new Label { Text = "Status:", Left = 10, Top = 24, Width = 48 };
        _cboStatus = new ComboBox
        {
            Left = 60,
            Top = 20,
            Width = 110,
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        _cboStatus.Items.AddRange(["New", "Reviewed", "Accepted"]);
        _cboStatus.SelectedIndex = 0;

        var lblReason = new Label { Text = "Reason:", Left = 182, Top = 24, Width = 54 };
        _txtReason = new TextBox
        {
            Left = 238,
            Top = 20,
            Width = 540,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
        };

        var btnSaveStatus = new Button
        {
            Text = "Save Status",
            Left = 790,
            Top = 19,
            Width = 115,
            Height = 26,
            Anchor = AnchorStyles.Top | AnchorStyles.Right
        };
        btnSaveStatus.Click += (_, _) => SaveSelectedStatus();

        var lblUser = new Label
        {
            Text = $"User: {_currentUserName}",
            Left = 916,
            Top = 24,
            Width = 172,
            ForeColor = WinFormsColor.DimGray,
            Anchor = AnchorStyles.Top | AnchorStyles.Right
        };

        grpStatus.Controls.AddRange([lblSt, _cboStatus, lblReason, _txtReason, btnSaveStatus, lblUser]);

        // Bottom buttons
        var btnZoom = new Button
        {
            Text = "Zoom in ACMV_Clash (3D)",
            Left = 12,
            Top = 620,
            Width = 185,
            Height = 32,
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left
        };
        btnZoom.Click += (_, _) =>
        {
            if (tabs.SelectedTab == tabDuplicates)
                ZoomSelectedDuplicate();
            else
                ZoomSelectedClash();
        };

        var btnExportCsv = new Button
        {
            Text = "Export CSV Report...",
            Left = 208,
            Top = 620,
            Width = 160,
            Height = 32,
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left
        };
        btnExportCsv.Click += (_, _) => ExportCsv();

        var btnClose = new Button
        {
            Text = "Close",
            Left = 1018,
            Top = 620,
            Width = 94,
            Height = 32,
            DialogResult = DialogResult.OK,
            Anchor = AnchorStyles.Bottom | AnchorStyles.Right
        };

        Controls.AddRange([pnlSummary, lblFilter, _cboFilterKind, tabs, grpStatus, btnZoom, btnExportCsv, btnClose]);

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
            if (filter == "Confirmed" && f.ResultKind != ClashResultKind.Confirmed) continue;
            if (filter == "Clearance" && f.ResultKind != ClashResultKind.Clearance) continue;
            if (filter == "Uncertain" && f.ResultKind != ClashResultKind.Uncertain) continue;
            if (filter == "New Only" && f.Status != ClashReviewStatus.New) continue;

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
                ClashResultKind.Clearance => WinFormsColor.DarkOrange,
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
        if (_lvClashes.SelectedItems.Count == 0 || _lvClashes.SelectedItems[0].Tag is not int idx)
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
        var current = _findingsMutable[idx];
        ClashStatusManager.UpsertStatus(_statusStore, current, newStatus, _currentUserName, reason, nowUtc);
        if (!TryRun("save the status", () => _onSaveStatusStore(_statusStore)))
            return;

        _findingsMutable[idx] = current with
        {
            Status = newStatus,
            StatusResetDueToChange = false,
            UpdatedBy = _currentUserName,
            UpdatedAtUtc = nowUtc,
            StatusReason = reason
        };

        PopulateClashList();
    }

    private void ZoomSelectedClash()
    {
        if (_lvClashes.SelectedItems.Count == 0 || _lvClashes.SelectedItems[0].Tag is not int idx)
            return;

        TryRun("zoom to the clash", () => _onZoomInClashView(_findingsMutable[idx].ClashBoxMm));
    }

    private void ZoomSelectedDuplicate()
    {
        if (_lvDuplicates.SelectedItems.Count == 0 || _lvDuplicates.SelectedItems[0].Tag is not ClashDuplicateFinding dup)
            return;

        TryRun("zoom to the duplicate", () => _onZoomInClashView(dup.RegionBoxMm));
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
            InitialDirectory = Directory.Exists(_defaultExportDir) ? _defaultExportDir : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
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
