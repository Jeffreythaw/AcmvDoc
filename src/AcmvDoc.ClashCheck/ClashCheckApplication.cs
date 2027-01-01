using System.Reflection;
using Autodesk.Revit.UI;
using AcmvDoc.ClashCheck.Commands;
using AcmvDoc.Core.Config;
using RevitTaskDialog = Autodesk.Revit.UI.TaskDialog;

namespace AcmvDoc.ClashCheck;

/// <summary>
/// Standalone Revit IExternalApplication entry point for the Clash Check add-in.
/// Exposes the "Clash Check" panel on the shared ribbon tab configured in
/// %AppData%\AcmvDoc\tab-name.txt (default "ACMV"), working independently or alongside
/// AcmvDoc.Revit and AcmvDoc.Schematic regardless of load order.
/// </summary>
public sealed class ClashCheckApplication : IExternalApplication
{
    public const string DefaultTabName = TabNameResolver.DefaultTabName;
    public const string PanelName = "Clash Check";

    public Result OnStartup(UIControlledApplication application)
    {
        try
        {
            var assemblyPath = Assembly.GetExecutingAssembly().Location;
            var assemblyDir = Path.GetDirectoryName(assemblyPath);

            UserConfigStorage.EnsureInitialized(assemblyDir);

            var tabName = UserConfigStorage.ResolveRibbonTabName(assemblyDir);
            RibbonPanel panel;
            try
            {
                panel = CreateOrGetPanel(application, tabName);
            }
            catch (Exception) when (!string.Equals(tabName, DefaultTabName, StringComparison.Ordinal))
            {
                tabName = DefaultTabName;
                panel = CreateOrGetPanel(application, tabName);
            }

            var btnClash = new PushButtonData(
                name: "ACMV_RunClashCheck",
                text: "ACMV\nClash Check",
                assemblyName: assemblyPath,
                className: typeof(RunClashCheckCommand).FullName)
            {
                ToolTip = "Check ACMV services against structural, architectural, and other MEP elements across host and linked models.",
                LongDescription = "Runs pre-check verification (unloaded links, closed worksets, link timestamps, grid/level alignment), performs bounding-box filtering plus solid intersection and outer-insulation clearance checks, separates duplicates, reports coverage gaps without ever falsely claiming zero clashes, isolates clashes in dedicated 3D view ACMV_Clash, persists review statuses locally inside the project, and exports formula-safe CSV reports without moving any model geometry."
            };

            RibbonIcon.Apply(btnClash);
            panel.AddItem(btnClash);
            application.ControlledApplication.DocumentClosing += OnClosing;
            AcmvDoc.Updates.UpdateRibbon.TryAdd(application, tabName);
            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            RevitTaskDialog.Show("ACMV Clash Check Startup Error", ex.Message);
            return Result.Failed;
        }
    }

    private static void OnClosing(object? sender, Autodesk.Revit.DB.Events.DocumentClosingEventArgs args) =>
        ClashResultsSession.Close(args.Document);

    public Result OnShutdown(UIControlledApplication application)
    {
        application.ControlledApplication.DocumentClosing -= OnClosing;
        ClashResultsSession.Close();
        return Result.Succeeded;
    }

    private static RibbonPanel CreateOrGetPanel(UIControlledApplication application, string tabName)
    {
        try
        {
            application.CreateRibbonTab(tabName);
        }
        catch (Autodesk.Revit.Exceptions.ArgumentException)
        {
            // Tab already exists (e.g., another AcmvDoc component loaded first).
        }
        catch (Autodesk.Revit.Exceptions.InvalidOperationException)
        {
            // Defensive guard if tab already exists.
        }

        return application.GetRibbonPanels(tabName)
            .FirstOrDefault(p => string.Equals(p.Name, PanelName, StringComparison.OrdinalIgnoreCase))
            ?? application.CreateRibbonPanel(tabName, PanelName);
    }
}
