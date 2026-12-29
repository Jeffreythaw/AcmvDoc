using System.Drawing;
using System.Windows.Forms;
using WinFormsColor = System.Drawing.Color;

namespace AcmvDoc.ClashCheck.UI;

/// <summary>
/// Modeless progress window with a Cancel button pumped during long clash runs on the Revit UI thread.
/// Cancelling stops evaluation gracefully and records all remaining unchecked elements as NotChecked.
/// </summary>
public sealed class ClashProgressDialog : System.Windows.Forms.Form
{
    private readonly ProgressBar _progressBar;
    private readonly Label _lblStatus;
    private readonly Button _btnCancel;
    private readonly CancellationTokenSource _cts = new();

    public CancellationToken Token => _cts.Token;

    public ClashProgressDialog()
    {
        Text = "ACMV Clash Check - Running...";
        Width = 480;
        Height = 165;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ControlBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9.0f);
        BackColor = WinFormsColor.White;

        _lblStatus = new Label
        {
            Text = "Preparing clash check...",
            Left = 16,
            Top = 16,
            Width = 432,
            Height = 24
        };

        _progressBar = new ProgressBar
        {
            Left = 16,
            Top = 46,
            Width = 432,
            Height = 22,
            Minimum = 0,
            Maximum = 100
        };

        _btnCancel = new Button
        {
            Text = "Cancel (mark remaining Not Checked)",
            Left = 218,
            Top = 82,
            Width = 230,
            Height = 30
        };
        _btnCancel.Click += (_, _) =>
        {
            _btnCancel.Enabled = false;
            _lblStatus.Text = "Cancelling... recording remaining elements as Not Checked...";
            _cts.Cancel();
        };

        Controls.AddRange([_lblStatus, _progressBar, _btnCancel]);
    }

    public void ReportProgress(int current, int total, string statusText)
    {
        if (IsDisposed)
            return;

        if (total > 0)
        {
            _progressBar.Maximum = total;
            _progressBar.Value = Math.Clamp(current, 0, total);
        }

        _lblStatus.Text = $"{current}/{total} - {statusText}";
        System.Windows.Forms.Application.DoEvents();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _cts.Dispose();
        base.Dispose(disposing);
    }
}
