using System.Drawing;
using System.Windows.Forms;
using AcmvDoc.Dialogs;

namespace AcmvDoc.ClashCheck.UI;

/// <summary>
/// Modeless progress window with a Cancel button pumped during long clash runs on the Revit UI thread.
/// Cancelling stops evaluation gracefully and records all remaining unchecked elements as NotChecked.
/// </summary>
public sealed class ClashProgressDialog : ScaledDialog
{
    private readonly ProgressBar _progressBar;
    private readonly Label _lblStatus;
    private readonly Button _btnCancel;
    private readonly CancellationTokenSource _cts = new();

    public CancellationToken Token => _cts.Token;

    public ClashProgressDialog()
        : base("ACMV Clash Check - Running...", new Size(520, 190), new Size(300, 60))
    {
        ControlBox = false;
        _lblStatus = Ui.Text("Preparing clash check...");
        _progressBar = new ProgressBar { Height = 22, Minimum = 0, Maximum = 100 };
        _btnCancel = Ui.Button("Cancel (mark remaining Not Checked)");
        _btnCancel.Click += (_, _) =>
        {
            _btnCancel.Enabled = false;
            _lblStatus.Text = "Cancelling... recording remaining elements as Not Checked...";
            _cts.Cancel();
        };

        SetContent(Ui.Rows((_lblStatus, 0), (_progressBar, 0), (new Panel(), 100)), Ui.Footer([], [_btnCancel]));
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

        _lblStatus.Text = total > 0 ? $"{current}/{total} - {statusText}" : $"{statusText}: {current}";
        System.Windows.Forms.Application.DoEvents();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _cts.Dispose();
        base.Dispose(disposing);
    }
}
