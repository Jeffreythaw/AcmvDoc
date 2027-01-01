using System.Reflection;
using Autodesk.Revit.UI;
using AcmvDoc.Core.Config;
using AcmvDoc.Revit.Commands;
using AcmvDoc.Revit.Services;

namespace AcmvDoc.Revit;

/// <summary>
/// Revit IExternalApplication entry point creating the configurable Ribbon Tab (default "ACMV")
/// with Auto Tag, View Template setup, PDF + DWG batch export, and Config Folder commands.
/// </summary>
public sealed class Application : IExternalApplication
{
    public const string DefaultTabName = TabNameResolver.DefaultTabName;
    public const string PanelName = "Documentation & Export";

    public Result OnStartup(UIControlledApplication application)
    {
        try
        {
            ConfigPathResolver.EnsureConfigInitialized();

            var tabName = ConfigPathResolver.ResolveRibbonTabName();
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

            var assemblyPath = Assembly.GetExecutingAssembly().Location;

            var btnStartHere = new PushButtonData(
                name: "ACMV_StartHere",
                text: "Start\nHere",
                assemblyName: assemblyPath,
                className: typeof(StartHereCommand).FullName)
            {
                ToolTip = "Check which AcmvDoc tools are ready in this project, see what is missing, and save a diagnostic report.",
                LongDescription = "Read-only check of the open Revit project, active view, linked models, sheets, systems, and loaded tag families. Opens no transaction and sends nothing anywhere."
            };

            var btnAutoTag = new PushButtonData(
                name: "ACMV_AutoTag",
                text: "Auto\nTag",
                assemblyName: assemblyPath,
                className: typeof(AutoTagCommand).FullName)
            {
                ToolTip = "Auto-tag untagged ACMV ducts, pipes, air terminals, equipment, and accessories in the active view (open model and loaded links).",
                LongDescription = "Tags visible host and linked ACMV elements in the active floor plan, ceiling plan, section, or elevation view. Groups inline duct and pipe runs per model, avoids overlapping tags, leaves new tags selected, and supports single-step Ctrl+Z undo."
            };

            var btnTemplate = new PushButtonData(
                name: "ACMV_SetupViewTemplate",
                text: "Setup & Apply\nView Template",
                assemblyName: assemblyPath,
                className: typeof(SetupAndApplyViewTemplateCommand).FullName)
            {
                ToolTip = "Create/update ACMV_Documentation View Template, ACMV filters, halftone Arch/Struct/MEP links, and apply to selected views/sheets.",
                LongDescription = "Reads acmv-doc-config.json to configure HiddenLine vector-safe View Template settings, view filter color and line weight overrides for ACMV services, and halftone overrides for Revit links and non-ACMV MEP services."
            };

            var btnExport = new PushButtonData(
                name: "ACMV_BatchExport",
                text: "Export PDF +\nDWG Pack",
                assemblyName: assemblyPath,
                className: typeof(BatchExportPdfDwgCommand).FullName)
            {
                ToolTip = "Batch export Vector PDF (individual + combined) and CP 83 + CTB-ready 2D DWG sheets with automatic Drawing_Register.csv.",
                LongDescription = "Exports selected sheets (or active sheet / all printable sheets) using the configured PDF and DWG settings, then writes Drawing_Register.csv and CTB_Mapping_Guide.csv."
            };

            var btnConfig = new PushButtonData(
                name: "ACMV_OpenConfig",
                text: "Open Config\nFolder",
                assemblyName: assemblyPath,
                className: typeof(OpenConfigFolderCommand).FullName)
            {
                ToolTip = "Open the editable acmv-doc-config.json, CTB_Mapping_Guide.csv, and tab-name.txt folder in Windows Explorer.",
                LongDescription = "Opens %AppData%\\AcmvDoc so you can adjust ACMV RGB/ACI colors, lineweights, CP 83 layer codes, PDF/DWG export options, or edit tab-name.txt to rename the ribbon tab (restart Revit to apply tab rename)."
            };

            RibbonIcon.Apply(btnStartHere);
            panel.AddItem(btnStartHere);
            panel.AddSeparator();
            RibbonIcon.Apply(btnAutoTag);
            panel.AddItem(btnAutoTag);
            panel.AddSeparator();
            RibbonIcon.Apply(btnTemplate);
            panel.AddItem(btnTemplate);
            RibbonIcon.Apply(btnExport);
            panel.AddItem(btnExport);
            panel.AddSeparator();
            RibbonIcon.Apply(btnConfig);
            panel.AddItem(btnConfig);
            AcmvDoc.Updates.UpdateRibbon.TryAdd(application, tabName);

            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            TaskDialog.Show("ACMV Add-in Startup Error", ex.Message);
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
            // Tab already exists (either another custom add-in tab or a built-in Revit tab;
            // if it is a built-in tab, GetRibbonPanels/CreateRibbonPanel below will throw and trigger fallback).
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
