using System.Drawing;
using System.Windows.Forms;
using AcmvDoc.Dialogs;
using AcmvDoc.Core.Export;
using AcmvDoc.Core.Schematic;
using WinFormsColor = System.Drawing.Color;

namespace AcmvDoc.Schematic.UI;

/// <summary>
/// Pre-check results window shown BEFORE any Revit Transaction begins.
/// - Lists every Error and Warning with its ElementId.
/// - Clicking a row or clicking "Select & Zoom" selects and zooms to the element in Revit.
/// - Exports the check report to CSV.
/// - When Errors exist, does not draw until the user
///   explicitly clicks "Draw anyway", which marks broken points as "INCOMPLETE - see check report".
/// </summary>
public sealed class PreCheckDialog : ScaledDialog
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
        : base($"ACMV - Pre-Check ({checkTitle})", new Size(980, 560), new Size(440, 200))
    {
        ArgumentNullException.ThrowIfNull(report);
        _report = report;
        _onSelectAndZoom = onSelectAndZoom;

        var statusText = _report.HasErrors
            ? $"Pre-check found {_report.ErrorCount} Error(s) and {_report.WarningCount} Warning(s). Nothing is drawn yet. Click 'Draw anyway' to draw now with the problem areas marked INCOMPLETE, or cancel and fix the model first."
            : _report.WarningCount > 0
                ? $"Pre-check passed with 0 Errors and {_report.WarningCount} Warning(s). Review warnings below or click 'Draw Schematic'."
                : "Pre-check passed with 0 Errors and 0 Warnings. Ready to draw.";

        var header = Ui.Text(statusText, bold: true, _report.HasErrors ? WinFormsColor.DarkRed : WinFormsColor.DarkGreen);

        _listView = Ui.Table(("Severity", 72), ("Code", 150), ("ElementId", 82), ("Category", 120), ("Mark", 86), ("Level", 80), ("System", 90), ("Details", 420));

        foreach (var f in _report.Findings)
        {
            var item = new ListViewItem(f.Severity.ToString())
            {
                Tag = f.ElementId,
                ForeColor = f.Severity == SchematicCheckSeverity.Error ? WinFormsColor.DarkRed : Ui.WarningColor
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

        var btnZoom = Ui.Button("Select & Zoom in Model", TriggerSelectZoom);

        var btnExportCsv = Ui.Button("Export Check CSV...");
        btnExportCsv.Click += (_, _) =>
        {
            using var sfd = new SaveFileDialog
            {
                Title = "Export Schematic Pre-Check CSV",
                Filter = "CSV files (*.csv)|*.csv|All files (*.*)|*.*",
                InitialDirectory = ExportFolder.NearestExisting(defaultCsvDirectory) ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                FileName = $"Schematic_PreCheck_{DateTimeOffset.Now.ToOffset(TimeSpan.FromHours(8)):yyyyMMdd_HHmmss}.csv"
            };

            if (sfd.ShowDialog(this) == DialogResult.OK)
            {
                try
                {
                    SchematicModelChecker.WriteCheckCsv(sfd.FileName, _report);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    MessageBox.Show(this, $"Could not save the CSV (close it if it is open in Excel):\n{ex.Message}", "ACMV - CSV Export", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                ExportedCsvPath = sfd.FileName;
                MessageBox.Show(this, $"Saved pre-check report:\n{sfd.FileName}", "ACMV - CSV Exported", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        };

        var btnCancel = Ui.CancelButton();
        var btnAction = Ui.Button(_report.HasErrors ? "Draw anyway" : "Draw Schematic", () =>
        {
            ProceedDraw = true;
            DrawAnywayWithErrors = _report.HasErrors;
            DialogResult = DialogResult.OK;
            Close();
        });

        // With errors, Enter does nothing: it must neither draw nor close the window unnoticed.
        AcceptButton = _report.HasErrors ? null : btnAction;
        CancelButton = btnCancel;

        SetContent(
            Ui.Rows((header, 0), (_listView, 100)),
            Ui.Footer([btnZoom, btnExportCsv], [btnAction, btnCancel]));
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
