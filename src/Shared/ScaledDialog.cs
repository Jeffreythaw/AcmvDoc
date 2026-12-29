using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace AcmvDoc.Dialogs;

/// <summary>
/// Base for every dialog. Content sits in layout panels that size themselves from the text, so nothing is
/// cut off at any Windows display scale. Buttons are docked at the bottom and always visible; on a small
/// screen the content above them scrolls. All sizes passed in are for 100% scale.
/// </summary>
public abstract class ScaledDialog : System.Windows.Forms.Form
{
    private const float BaseDpi = 96f;
    private static readonly Size SmallestWindow = new(420, 300);

    private readonly Size _designSize;
    private readonly Size _minimumContent;
    private readonly Panel _body = new() { Dock = DockStyle.Fill, AutoScroll = true };

    protected ScaledDialog(string title, Size designSize, Size minimumContent)
    {
        SuspendLayout();
        _designSize = designSize;
        _minimumContent = minimumContent;
        Text = title;
        Font = new Font("Segoe UI", 9f);
        AutoScaleDimensions = new SizeF(BaseDpi, BaseDpi);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimizeBox = false;
        ShowIcon = false;
        BackColor = System.Drawing.Color.White;
    }

    /// <summary>
    /// Opens on top of Revit. Without an owner, a dialog that appears after a long step can end up behind
    /// Revit's window while Revit waits for it, and it looks as if nothing happens.
    /// </summary>
    public new DialogResult ShowDialog() => MainWindow() is { } owner ? base.ShowDialog(owner) : base.ShowDialog();

    public new void Show()
    {
        if (MainWindow() is { } owner)
            base.Show(owner);
        else
            base.Show();
    }

    /// <summary>Call once, last in the constructor.</summary>
    protected void SetContent(Control content, Control footer)
    {
        content.Dock = DockStyle.Fill;
        content.Padding = new Padding(10, 8, 10, 4);
        _body.Controls.Add(content);
        footer.Dock = DockStyle.Bottom;
        footer.Padding = new Padding(10, 4, 10, 8);

        // The last control added is docked first, so the footer keeps its height and the body takes the rest.
        Controls.Add(_body);
        Controls.Add(footer);
        ResumeLayout(performLayout: true);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        ApplyScale();

        var area = Screen.FromControl(this).WorkingArea;
        MinimumSize = Fit(Scaled(Fit(SmallestWindow, _designSize)), area.Size);
        Size = Fit(Scaled(_designSize), area.Size);
        Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        // Focusing the first list may have scrolled the headings out of view.
        _body.AutoScrollPosition = Point.Empty;
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        ApplyScale();
    }

    private void ApplyScale()
    {
        _body.AutoScrollMinSize = Scaled(_minimumContent);
        foreach (var column in Descendants(this).OfType<ListView>().SelectMany(l => l.Columns.Cast<ColumnHeader>()))
            if (column.Tag is int width)
                column.Width = (int)Math.Round(width * DeviceDpi / BaseDpi);
    }

    private static NativeOwner? MainWindow()
    {
        using var process = Process.GetCurrentProcess();
        return process.MainWindowHandle is var handle && handle != IntPtr.Zero ? new NativeOwner(handle) : null;
    }

    private sealed record NativeOwner(IntPtr Handle) : IWin32Window;

    private Size Scaled(Size size) =>
        new((int)Math.Round(size.Width * DeviceDpi / BaseDpi), (int)Math.Round(size.Height * DeviceDpi / BaseDpi));

    private static Size Fit(Size size, Size limit) =>
        new(Math.Min(size.Width, limit.Width), Math.Min(size.Height, limit.Height));

    private static IEnumerable<Control> Descendants(Control parent) =>
        parent.Controls.Cast<Control>().SelectMany(c => Descendants(c).Prepend(c));
}
