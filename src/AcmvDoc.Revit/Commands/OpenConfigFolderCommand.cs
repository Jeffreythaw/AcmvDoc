using System.Diagnostics;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using AcmvDoc.Commands;
using AcmvDoc.Revit.Services;

namespace AcmvDoc.Revit.Commands;

[Transaction(TransactionMode.ReadOnly)]
public sealed class OpenConfigFolderCommand : SafeCommand
{
    protected override string Title => "ACMV - Config";

    protected override Result Run(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var configPath = ConfigPathResolver.EnsureConfigInitialized();
        var configDir = Path.GetDirectoryName(configPath) ?? ConfigPathResolver.GetUserConfigDirectory();

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = configDir,
                UseShellExecute = true
            });

            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            TaskDialog.Show(
                "ACMV - Config Folder",
                $"Config folder path:\n{configDir}\n\nCould not launch File Explorer automatically: {ex.Message}");
            return Result.Succeeded;
        }
    }
}
