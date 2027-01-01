using System.Diagnostics;
using System.Windows.Media.Imaging;
using Autodesk.Revit.UI;

namespace AcmvDoc;

internal static class RibbonIcon
{
    public static void Apply(PushButtonData button)
    {
        try
        {
            var large = Load($"{button.Name}.32.png");
            var small = Load($"{button.Name}.16.png");
            button.LargeImage = large;
            button.Image = small;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Cannot load ribbon icon for {0}: {1}", button.Name, ex.Message);
        }
    }

    private static BitmapSource Load(string name)
    {
        using var stream = typeof(RibbonIcon).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Missing resource {name}");
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }
}
