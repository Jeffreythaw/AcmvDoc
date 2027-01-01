using System.Reflection;
using Autodesk.Revit.UI;
using AcmvDoc.Core.Config;
using AcmvDoc.ModelCheck.Commands;
using RevitTaskDialog = Autodesk.Revit.UI.TaskDialog;

namespace AcmvDoc.ModelCheck;

/// <summary>
/// Standalone Revit IExternalApplication entry point for the ACMV Model Check add-in.
/// Exposes the "Model Check" panel on the shared ribbon tab configured in
/// %AppData%\AcmvDoc\tab-name.txt (default "ACMV"), working independently or alongside
/// AcmvDoc.Revit, AcmvDoc.Schematic, and AcmvDoc.ClashCheck regardless of load order.
/// </summary>
public sealed class ModelCheckApplication : IExternalApplication
{
    public const string DefaultTabName = TabNameResolver.DefaultTabName;
    public const string PanelName = "Model Check";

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

            var btnModelCheck = new PushButtonData(
                name: "ACMV_RunModelCheck",
                text: "ACMV\nModel Check",
                assemblyName: assemblyPath,
                className: typeof(RunModelCheckCommand).FullName)
            {
                ToolTip = "Report-only ACMV model QA check (family, elbow ratio, size, connections, system, flow, parameters, insulation, level, tags, duplicates, material).",
                LongDescription = "Checks ACMV elements across host and optional linked models without editing, moving, or auto-fixing any model geometry. Displays per-rule coverage first, groups findings by rule and type, isolates findings in dedicated 3D view ACMV_ModelCheck, stores review statuses locally in ProjectInformation Extensible Storage, and exports formula-safe CSV reports."
            };

            RibbonIcon.Apply(btnModelCheck);
            panel.AddItem(btnModelCheck);
            AcmvDoc.Updates.UpdateRibbon.TryAdd(application, tabName);
            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            RevitTaskDialog.Show("ACMV Model Check Startup Error", ex.Message);
            return Result.Failed;
        }
    }

    public Result OnShutdown(UIControlledApplication application)
    {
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
