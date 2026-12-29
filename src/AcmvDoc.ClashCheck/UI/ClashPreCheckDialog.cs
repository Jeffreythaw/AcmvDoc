using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using AcmvDoc.Dialogs;
using AcmvDoc.Core.ClashCheck;
using WinFormsColor = System.Drawing.Color;

namespace AcmvDoc.ClashCheck.UI;

/// <summary>
/// Pre-check dialog displayed BEFORE running clash evaluation:
/// - Shows linked model file names &amp; modification dates and asks user to confirm they are current.
/// - Lists unloaded links, closed worksets, clearance warnings, and Grid/Level alignment results.
/// - When any link is misaligned beyond tolerance, stops by default (Cancel is AcceptButton)
///   and requires an explicit click on "Continue anyway (mark misaligned links Uncertain)".
/// </summary>
public sealed class ClashPreCheckDialog : ScaledDialog
{
    private readonly CheckBox _chkConfirmLinks;
    private readonly Button _btnProceed;

    public bool ProceedCheck { get; private set; }
    public bool ContinueOnMisalignedLinks { get; private set; }

    public ClashPreCheckDialog(ClashPreCheckReport report)
        : base("ACMV Clash Check - Pre-Check & Link Verification", new Size(1000, 640), new Size(560, 340))
    {
        ArgumentNullException.ThrowIfNull(report);

        var headerText = report.HasMisalignedLinks
            ? "STOP: One or more linked models are MISALIGNED beyond tolerance. Review Grid/Level offsets below. Cancel is default; continuing marks all results from misaligned links as Uncertain."
            : report.Warnings.Count > 0
                ? $"Pre-check found {report.Warnings.Count} warning(s) ({report.UnloadedLinkCount} unloaded link(s), {report.ClosedWorksetCount} closed workset(s)). Verify link files/dates before running."
                : "Pre-check passed. Verify link file names and dates below before running.";

        var header = Ui.Text(
            headerText,
            bold: true,
            report.HasMisalignedLinks ? WinFormsColor.DarkRed : report.Warnings.Count > 0 ? Ui.WarningColor : WinFormsColor.DarkGreen);

        var lvLinks = Ui.Table(("Link Name", 180), ("File Name", 190), ("Last Modified (SGT)", 140), ("Alignment Status", 120), ("Details", 320));

        var alignByUid = report.LinkAlignments.ToDictionary(a => a.LinkUniqueId, StringComparer.Ordinal);
        foreach (var link in report.Links)
        {
            alignByUid.TryGetValue(link.LinkUniqueId, out var align);
            var dateStr = link.LastModifiedUtc.HasValue
                ? link.LastModifiedUtc.Value.ToOffset(TimeSpan.FromHours(8)).ToString("dd MMM yyyy HH:mm", CultureInfo.InvariantCulture)
                : "Unavailable / Cloud";
            var statusStr = align is not null ? align.Status.ToString() : (link.IsLoaded ? "Loaded" : "Unloaded");
            var item = new ListViewItem(link.LinkName);
            item.SubItems.Add(link.FileName);
            item.SubItems.Add(dateStr);
            item.SubItems.Add(statusStr);
            item.SubItems.Add(align?.Details ?? string.Empty);

            if (align?.Status == LinkAlignmentStatus.Misaligned)
                item.ForeColor = WinFormsColor.DarkRed;
            else if (align?.Status is LinkAlignmentStatus.Unloaded or LinkAlignmentStatus.CannotVerify)
                item.ForeColor = Ui.WarningColor;

            lvLinks.Items.Add(item);
        }

        var lvWarnings = Ui.Table(("Level", 80), ("Code", 190), ("Model", 170), ("Details", 510));

        foreach (var w in report.Warnings)
        {
            var item = new ListViewItem(w.IsBlocking ? "BLOCKING" : "Warning")
            {
                ForeColor = w.IsBlocking ? WinFormsColor.DarkRed : Ui.WarningColor
            };
            item.SubItems.Add(w.Code);
            item.SubItems.Add(w.ModelName);
            item.SubItems.Add(w.Details);
            lvWarnings.Items.Add(item);
        }

        _chkConfirmLinks = Ui.Check(
            report.Links.Count > 0
                ? "I confirm the listed linked model file names and modification dates are current."
                : "No linked models selected (Host model only).",
            isChecked: report.Links.Count == 0);
        _chkConfirmLinks.Enabled = report.Links.Count > 0;

        var btnCancel = Ui.CancelButton();
        _btnProceed = Ui.Button(report.HasMisalignedLinks ? "Continue anyway (Uncertain)" : "Run Clash Check");
        _btnProceed.Enabled = _chkConfirmLinks.Checked;

        _chkConfirmLinks.CheckedChanged += (_, _) => _btnProceed.Enabled = _chkConfirmLinks.Checked;

        _btnProceed.Click += (_, _) =>
        {
            ProceedCheck = true;
            ContinueOnMisalignedLinks = report.HasMisalignedLinks;
            DialogResult = DialogResult.OK;
            Close();
        };

        // Safe default: if links are misaligned, pressing Enter cancels instead of continuing
        AcceptButton = report.HasMisalignedLinks ? btnCancel : _btnProceed;
        CancelButton = btnCancel;

        SetContent(
            Ui.Rows(
                (header, 0),
                (Ui.Text("Linked Models (File Name, Modified Date & Grid/Level Alignment):", bold: true), 0),
                (lvLinks, 50),
                (Ui.Text("Pre-Check Findings (Unloaded Links, Closed Worksets, Alignment, Clearance):", bold: true), 0),
                (lvWarnings, 50),
                (_chkConfirmLinks, 0)),
            Ui.Footer([], [_btnProceed, btnCancel]));
    }
}
