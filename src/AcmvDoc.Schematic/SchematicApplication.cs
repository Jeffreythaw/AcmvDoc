using System.Reflection;
using Autodesk.Revit.UI;
using AcmvDoc.Core.Config;
using AcmvDoc.Schematic.Commands;
using RevitTaskDialog = Autodesk.Revit.UI.TaskDialog;

namespace AcmvDoc.Schematic;

/// <summary>
/// Standalone Revit IExternalApplication entry point for the Schematic add-in.
/// Exposes MEP Schematic, Electrical SLD, and BMS Schematic under a single "Schematic" panel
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

            var btnSld = new PushButtonData(
                name: "ACMV_GenerateElectricalSld",
                text: "Electrical\nSLD",
                assemblyName: assemblyPath,
                className: typeof(GenerateElectricalSldCommand).FullName)
            {
                ToolTip = "Pre-check and generate an Electrical Single-Line Diagram (MSB -> SMSB -> DB -> Load) Drafting View.",
                LongDescription = "Builds a multi-tier Electrical SLD strictly from Revit ElectricalSystem and panel parameters (marking missing ratings/cable sizes as TBC without guessing), groups loads by circuit, checks for panel feed cycles, and stamps the engineering coordination disclaimer."
            };

            var btnBms = new PushButtonData(
                name: "ACMV_GenerateBmsSchematic",
                text: "BMS\nSchematic",
                assemblyName: assemblyPath,
                className: typeof(GenerateBmsSchematicCommand).FullName)
            {
                ToolTip = "Export BMS points CSV template, pre-check, and generate a BMS Control & Points schematic Drafting View.",
                LongDescription = "Draws model control/data/communication circuits and user-supplied BMS points (AI/AO/DI/DO) from a CSV template populated with selected equipment (AHU, FCU, pump, fan, chiller), never fabricating unlisted points, and stamps the engineering coordination disclaimer."
            };

            panel.AddItem(btnMep);
            panel.AddItem(btnSld);
            panel.AddItem(btnBms);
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
