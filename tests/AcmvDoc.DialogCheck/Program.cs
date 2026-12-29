using System.Drawing;
using System.Drawing.Imaging;

namespace AcmvDoc.DialogCheck;

internal static class Program
{
    /// <summary>Usage: AcmvDoc.DialogCheck [folder for screenshots] [--pause]</summary>
    [STAThread]
    private static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        var folder = args.Length > 0 ? Directory.CreateDirectory(args[0]).FullName : null;
        var failures = new List<string>();

        foreach (var (name, create) in SampleDialogs.All)
        {
            using var form = create();
            form.Show();
            Application.DoEvents();
            Console.WriteLine($"{name}: {form.Width}x{form.Height} at {form.DeviceDpi} dpi");
            Check(form, name, failures);
            Save(form, folder, name);
            if (args.Contains("--pause"))
                Pause(TimeSpan.FromSeconds(4));

            // A small laptop screen: the buttons must still be reachable, the rest may scroll.
            form.Size = new Size(form.Width / 2, form.Height / 2);
            Application.DoEvents();
            foreach (var button in Descendants(form).OfType<Button>().Where(b => b == form.AcceptButton || b == form.CancelButton))
                CheckInsideParents(button, form, $"{name} (small window)", failures);
            Save(form, folder, name + "-small");
        }

        failures.ForEach(f => Console.WriteLine($"FAIL {f}"));
        Console.WriteLine(failures.Count == 0 ? "All dialogs OK" : $"{failures.Count} problem(s)");
        return failures.Count == 0 ? 0 : 1;
    }

    /// <summary>Leaves the window open so it can be looked at on the screen.</summary>
    private static void Pause(TimeSpan time)
    {
        for (var until = DateTime.UtcNow + time; DateTime.UtcNow < until; Thread.Sleep(50))
            Application.DoEvents();
    }

    private static void Check(Form form, string name, List<string> failures)
    {
        foreach (var control in Descendants(form).Where(c => c.Visible))
        {
            CheckInsideParents(control, form, name, failures);

            if (control is Label or ButtonBase)
            {
                var needed = control.GetPreferredSize(new Size(control.Width, int.MaxValue));
                if (needed.Width > control.Width + 1 || needed.Height > control.Height + 1)
                    failures.Add($"{name}: text cut in '{control.Text}', has {control.Size}, needs {needed}");
            }

            if (control is ListBox or ListView && control.Height < 3 * control.Font.Height)
                failures.Add($"{name}: list only {control.Height} px high");

            foreach (var other in control.Parent!.Controls.Cast<Control>().Where(o => o.Visible && control.Parent is TableLayoutPanel))
                if (control.TabIndex < other.TabIndex && control.Bounds.IntersectsWith(other.Bounds))
                    failures.Add($"{name}: '{control.Text}' overlaps '{other.Text}'");
        }
    }

    private static void CheckInsideParents(Control control, Form form, string name, List<string> failures)
    {
        for (var parent = control.Parent; parent is not null; parent = parent.Parent)
        {
            var bounds = parent.RectangleToClient(control.RectangleToScreen(control.ClientRectangle));
            var scrolls = parent is ScrollableControl { VerticalScroll.Visible: true };
            if (!scrolls && !parent.ClientRectangle.Contains(bounds))
                failures.Add($"{name}: {control.GetType().Name} '{control.Text}' {bounds} is outside {parent.GetType().Name} {parent.ClientRectangle}");
            // What is above or below a scrolling area can be scrolled to.
            if (parent == form || scrolls)
                return;
        }
    }

    private static void Save(Form form, string? folder, string name)
    {
        if (folder is null)
            return;
        using var image = new Bitmap(form.Width, form.Height);
        form.Invalidate(invalidateChildren: true);
        form.DrawToBitmap(image, new Rectangle(Point.Empty, form.Size));
        // A list box paints its items into a bitmap reliably only while it has the focus, so each one is drawn again.
        foreach (var list in Descendants(form).OfType<ListBox>().Where(l => l.Visible && !name.EndsWith("-small", StringComparison.Ordinal)))
        {
            var wasEnabled = list.Enabled;
            list.Enabled = true;
            list.Focus();
            Application.DoEvents();
            using var part = new Bitmap(list.Width, list.Height);
            list.DrawToBitmap(part, new Rectangle(Point.Empty, list.Size));
            var corner = list.PointToScreen(Point.Empty);
            using var graphics = Graphics.FromImage(image);
            graphics.DrawImageUnscaled(part, corner.X - form.PointToScreen(Point.Empty).X, corner.Y - form.PointToScreen(Point.Empty).Y);
            list.Enabled = wasEnabled;
        }
        image.Save(Path.Combine(folder, name + ".png"), ImageFormat.Png);
    }

    private static IEnumerable<Control> Descendants(Control parent) =>
        parent.Controls.Cast<Control>().SelectMany(c => Descendants(c).Prepend(c));
}
