using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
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
public sealed class ClashPreCheckDialog : System.Windows.Forms.Form
{
    private readonly CheckBox _chkConfirmLinks;
    private readonly Button _btnProceed;

    public bool ProceedCheck { get; private set; }
    public bool ContinueOnMisalignedLinks { get; private set; }

    public ClashPreCheckDialog(ClashPreCheckReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        Text = "ACMV Clash Check - Pre-Check & Link Verification";
        Width = 900;
        Height = 580;
        MinimumSize = new Size(820, 500);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.Sizable;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.0f);
        BackColor = WinFormsColor.White;

        var headerText = report.HasMisalignedLinks
            ? "STOP: One or more linked models are MISALIGNED beyond tolerance. Review Grid/Level offsets below. Cancel is default; continuing marks all results from misaligned links as Uncertain."
            : report.Warnings.Count > 0
                ? $"Pre-check found {report.Warnings.Count} warning(s) ({report.UnloadedLinkCount} unloaded link(s), {report.ClosedWorksetCount} closed workset(s)). Verify link files/dates before running."
                : "Pre-check passed. Verify link file names and dates below before running.";

        var lblHeader = new Label
        {
            Text = headerText,
            Left = 14,
            Top = 12,
            Width = 854,
            Height = 40,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            ForeColor = report.HasMisalignedLinks ? WinFormsColor.DarkRed : (report.Warnings.Count > 0 ? WinFormsColor.DarkGoldenrod : WinFormsColor.DarkGreen),
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
        };

        var lblLinks = new Label { Text = "Linked Models (File Name, Modified Date & Grid/Level Alignment):", Left = 14, Top = 56, Width = 600, Font = new Font("Segoe UI", 9.0f, FontStyle.Bold) };

        var lvLinks = new ListView
        {
            Left = 14,
            Top = 78,
            Width = 854,
            Height = 180,
            View = View.Details,
            FullRowSelect = true,
            GridLines = true,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
        };
        lvLinks.Columns.Add("Link Name", 170);
        lvLinks.Columns.Add("File Name", 170);
        lvLinks.Columns.Add("Last Modified (SGT)", 135);
        lvLinks.Columns.Add("Alignment Status", 120);
        lvLinks.Columns.Add("Details", 250);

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
                item.ForeColor = WinFormsColor.DarkGoldenrod;

            lvLinks.Items.Add(item);
        }

        var lblWarnings = new Label { Text = "Pre-Check Findings (Unloaded Links, Closed Worksets, Alignment, Clearance):", Left = 14, Top = 268, Width = 700, Font = new Font("Segoe UI", 9.0f, FontStyle.Bold) };

        var lvWarnings = new ListView
        {
            Left = 14,
            Top = 290,
            Width = 854,
            Height = 160,
            View = View.Details,
            FullRowSelect = true,
            GridLines = true,
            Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
        };
        lvWarnings.Columns.Add("Level", 80);
        lvWarnings.Columns.Add("Code", 180);
        lvWarnings.Columns.Add("Model", 160);
        lvWarnings.Columns.Add("Details", 420);

        foreach (var w in report.Warnings)
        {
            var item = new ListViewItem(w.IsBlocking ? "BLOCKING" : "Warning")
            {
                ForeColor = w.IsBlocking ? WinFormsColor.DarkRed : WinFormsColor.DarkOrange
            };
            item.SubItems.Add(w.Code);
            item.SubItems.Add(w.ModelName);
            item.SubItems.Add(w.Details);
            lvWarnings.Items.Add(item);
        }

        _chkConfirmLinks = new CheckBox
        {
            Text = report.Links.Count > 0
                ? "I confirm the listed linked model file names and modification dates are current."
                : "No linked models selected (Host model only).",
            Left = 14,
            Top = 462,
            Width = 854,
            Checked = report.Links.Count == 0,
            Enabled = report.Links.Count > 0,
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
        };

        var btnCancel = new Button
        {
            Text = "Cancel",
            Left = 774,
            Top = 496,
            Width = 94,
            Height = 32,
            DialogResult = DialogResult.Cancel,
            Anchor = AnchorStyles.Bottom | AnchorStyles.Right
        };

        _btnProceed = new Button
        {
            Text = report.HasMisalignedLinks
                ? "Continue anyway (Uncertain)"
                : "Run Clash Check",
            Left = 550,
            Top = 496,
            Width = 214,
            Height = 32,
            Enabled = _chkConfirmLinks.Checked,
            Anchor = AnchorStyles.Bottom | AnchorStyles.Right
        };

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

        Controls.AddRange([lblHeader, lblLinks, lvLinks, lblWarnings, lvWarnings, _chkConfirmLinks, _btnProceed, btnCancel]);
    }
}
