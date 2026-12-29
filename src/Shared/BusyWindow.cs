using System.Drawing;
using System.Windows.Forms;

namespace AcmvDoc.Dialogs;

/// <summary>Shows what a long step is doing, so Revit does not look frozen. It repaints itself and never pumps other input.</summary>
public sealed class BusyWindow : ScaledDialog
{
    private readonly Label _status = Ui.Text("Working...");

    public BusyWindow(string title)
        : base(title, new Size(460, 150), new Size(260, 40))
    {
        ControlBox = false;
        SetContent(Ui.Rows((_status, 0), (new Panel(), 100)), Ui.Footer([], []));
    }

    public void Say(string text)
    {
        _status.Text = text;
        if (!Visible)
            Show();
        Refresh();
    }
}
