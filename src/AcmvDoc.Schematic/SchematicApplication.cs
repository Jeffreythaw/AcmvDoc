using System.Reflection;
using Autodesk.Revit.UI;
using AcmvDoc.Core.Config;
using AcmvDoc.Schematic.Commands;
using RevitTaskDialog = Autodesk.Revit.UI.TaskDialog;

namespace AcmvDoc.Schematic;

/// <summary>
/// Standalone Revit IExternalApplication entry point for the Schematic add-in.
/// Exposes MEP Schematic under a "Schematic" panel
/// on the shared ribbon tab configured in %AppData%\AcmvDoc\tab-name.txt (default "ACMV"),
/// regardless of whether AcmvDoc.Revit or AcmvDoc.Schematic loads first.
/// </summary>
public sealed class SchematicApplication : IExternalApplication
{
    public const string DefaultTabName = TabNameResolver.DefaultTabName;
    public const string PanelName = "Schematic";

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
                // Fall back to default "ACMV" if custom tab collides with a built-in Revit tab or fails API validation.
                tabName = DefaultTabName;
                panel = CreateOrGetPanel(application, tabName);
            }

            var btnMep = new PushButtonData(
                name: "ACMV_GenerateMepSchematic",
                text: "MEP\nSchematic",
                assemblyName: assemblyPath,
                className: typeof(GenerateSchematicCommand).FullName)
            {
                ToolTip = "Pre-check and generate a 2D MEP Piping / Ductwork schematic Drafting View from model connectors.",
                LongDescription = "Reads all PipingSystem and MechanicalSystem definitions from the Revit model, runs pre-check validation with click-to-zoom and CSV export, builds a level-banded schematic with vertical risers and configurable symbols (no external families), groups repeated branch terminals, preserves user annotations via Extensible Storage, and verifies drawn counts."
            };

            RibbonIcon.Apply(btnMep);
            panel.AddItem(btnMep);
            AcmvDoc.Updates.UpdateRibbon.TryAdd(application, tabName);

            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            RevitTaskDialog.Show("ACMV Schematic Startup Error", ex.Message);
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
            // Tab already exists (e.g. AcmvDoc.Revit loaded first, or another custom/built-in tab exists).
        }
        catch (Autodesk.Revit.Exceptions.InvalidOperationException)
        {
            // Defensive guard if tab creation reports already-present state; GetRibbonPanels/CreateRibbonPanel below verifies usability.
        }

        return application.GetRibbonPanels(tabName)
            .FirstOrDefault(p => string.Equals(p.Name, PanelName, StringComparison.OrdinalIgnoreCase))
            ?? application.CreateRibbonPanel(tabName, PanelName);
    }
}
