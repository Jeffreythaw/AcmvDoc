using System.Drawing;
using System.Windows.Forms;
using AcmvDoc.Core.Schematic;
using WinFormsColor = System.Drawing.Color;

namespace AcmvDoc.Schematic.UI;

/// <summary>
/// Pre-check results window shown BEFORE any Revit Transaction begins.
/// - Lists every Error and Warning with its ElementId.
/// - Clicking a row or clicking "Select & Zoom" selects and zooms to the element in Revit.
/// - Exports the check report to CSV.
/// - When Errors exist, blocks drawing by default (Cancel is default) until the user
///   explicitly clicks "Draw anyway", which marks broken points as "INCOMPLETE - see check report".
/// </summary>
public sealed class PreCheckDialog : System.Windows.Forms.Form
{
    private readonly SchematicPreCheckReport _report;
    private readonly Action<long>? _onSelectAndZoom;
    private readonly ListView _listView;

    public bool ProceedDraw { get; private set; }
    public bool DrawAnywayWithErrors { get; private set; }
    public string? ExportedCsvPath { get; private set; }

    public PreCheckDialog(
        SchematicPreCheckReport report,
        string checkTitle,
        string defaultCsvDirectory,
        Action<long>? onSelectAndZoom)
    {
        ArgumentNullException.ThrowIfNull(report);
        _report = report;
        _onSelectAndZoom = onSelectAndZoom;

        Text = $"ACMV - Pre-Check ({checkTitle})";
        Width = 860;
        Height = 520;
        MinimumSize = new Size(760, 420);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.Sizable;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.0f);
        BackColor = WinFormsColor.White;

        var statusText = _report.HasErrors
            ? $"Pre-check found {_report.ErrorCount} Error(s) and {_report.WarningCount} Warning(s). Drawing is blocked by default; fix errors or click 'Draw anyway' to mark incomplete areas."
            : _report.WarningCount > 0
                ? $"Pre-check passed with 0 Errors and {_report.WarningCount} Warning(s). Review warnings below or click 'Draw Schematic'."
                : "Pre-check passed with 0 Errors and 0 Warnings. Ready to draw.";

        var headerLabel = new Label
        {
            Text = statusText,
            Left = 14,
            Top = 12,
            Width = 814,
            Height = 36,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            ForeColor = _report.HasErrors ? WinFormsColor.DarkRed : WinFormsColor.DarkGreen,
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
        };

        _listView = new ListView
        {
            Left = 14,
            Top = 52,
            Width = 814,
            Height = 364,
            View = View.Details,
            FullRowSelect = true,
            GridLines = true,
            MultiSelect = false,
            Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
        };

        _listView.Columns.Add("Severity", 72);
        _listView.Columns.Add("Code", 150);
        _listView.Columns.Add("ElementId", 82);
        _listView.Columns.Add("Category", 120);
        _listView.Columns.Add("Mark", 86);
        _listView.Columns.Add("Level", 80);
        _listView.Columns.Add("System", 90);
        _listView.Columns.Add("Details", 320);

        foreach (var f in _report.Findings)
        {
            var item = new ListViewItem(f.Severity.ToString())
            {
                Tag = f.ElementId,
                ForeColor = f.Severity == SchematicCheckSeverity.Error ? WinFormsColor.DarkRed : WinFormsColor.DarkOrange
            };
            item.SubItems.Add(f.Code.ToString());
            item.SubItems.Add(f.ElementId > 0 ? f.ElementId.ToString() : "-");
            item.SubItems.Add(f.Category);
            item.SubItems.Add(f.Mark);
            item.SubItems.Add(f.LevelName);
            item.SubItems.Add(f.SystemName);
            item.SubItems.Add(f.Details);
            _listView.Items.Add(item);
        }

        _listView.ItemActivate += (_, _) => TriggerSelectZoom();

        var btnZoom = new Button
        {
            Text = "Select && Zoom in Model",
            Left = 14,
            Top = 430,
            Width = 165,
            Height = 30,
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left
        };
        btnZoom.Click += (_, _) => TriggerSelectZoom();

        var btnExportCsv = new Button
        {
            Text = "Export Check CSV...",
            Left = 188,
            Top = 430,
            Width = 148,
            Height = 30,
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left
        };
        btnExportCsv.Click += (_, _) =>
        {
            using var sfd = new SaveFileDialog
            {
                Title = "Export Schematic Pre-Check CSV",
                Filter = "CSV files (*.csv)|*.csv|All files (*.*)|*.*",
                InitialDirectory = Directory.Exists(defaultCsvDirectory) ? defaultCsvDirectory : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                FileName = $"Schematic_PreCheck_{DateTimeOffset.Now.ToOffset(TimeSpan.FromHours(8)):yyyyMMdd_HHmmss}.csv"
            };

            if (sfd.ShowDialog(this) == DialogResult.OK)
            {
                SchematicModelChecker.WriteCheckCsv(sfd.FileName, _report);
                ExportedCsvPath = sfd.FileName;
                MessageBox.Show(this, $"Saved pre-check report:\n{sfd.FileName}", "ACMV - CSV Exported", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        };

        var btnCancel = new Button
        {
            Text = "Cancel",
            Left = 738,
            Top = 430,
            Width = 90,
            Height = 30,
            DialogResult = DialogResult.Cancel,
            Anchor = AnchorStyles.Bottom | AnchorStyles.Right
        };

        Button btnAction;
        if (_report.HasErrors)
        {
            btnAction = new Button
            {
                Text = "Draw anyway",
                Left = 588,
                Top = 430,
                Width = 140,
                Height = 30,
                Anchor = AnchorStyles.Bottom | AnchorStyles.Right
            };
            btnAction.Click += (_, _) =>
            {
                ProceedDraw = true;
                DrawAnywayWithErrors = true;
                DialogResult = DialogResult.OK;
                Close();
            };

            // Safe default: pressing Enter cancels instead of drawing an errored model
            AcceptButton = btnCancel;
            CancelButton = btnCancel;
        }
        else
        {
            btnAction = new Button
            {
                Text = "Draw Schematic",
                Left = 588,
                Top = 430,
                Width = 140,
                Height = 30,
                Anchor = AnchorStyles.Bottom | AnchorStyles.Right
            };
            btnAction.Click += (_, _) =>
            {
                ProceedDraw = true;
                DrawAnywayWithErrors = false;
                DialogResult = DialogResult.OK;
                Close();
            };

            AcceptButton = btnAction;
            CancelButton = btnCancel;
        }

        Controls.AddRange([headerLabel, _listView, btnZoom, btnExportCsv, btnAction, btnCancel]);
    }

    private void TriggerSelectZoom()
    {
        if (_listView.SelectedItems.Count == 0 || _onSelectAndZoom is null)
            return;

        if (_listView.SelectedItems[0].Tag is long elemId && elemId > 0)
        {
            _onSelectAndZoom(elemId);
        }
    }
}
