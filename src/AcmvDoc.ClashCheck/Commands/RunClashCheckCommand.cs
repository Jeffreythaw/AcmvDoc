using System.Reflection;
using System.Windows.Forms;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using AcmvDoc.ClashCheck.Services;
using AcmvDoc.ClashCheck.UI;
using AcmvDoc.Core.ClashCheck;
using AcmvDoc.Core.Config;
using AcmvDoc.Core.Models;
using RevitTaskDialog = Autodesk.Revit.UI.TaskDialog;

namespace AcmvDoc.ClashCheck.Commands;

/// <summary>
/// Main Revit command for ACMV Clash Check.
/// Runs setup -> extraction -> pre-check (with link file/date confirmation and grid/level alignment gate)
/// -> cancelable broad-phase + solid intersection evaluation -> interactive results window with
/// ACMV_Clash 3D section-box zoom, local project status tracking, and formula-safe CSV export.
/// Never moves or modifies ducts, pipes, or any user views.
/// </summary>
[Transaction(TransactionMode.Manual)]
public sealed class RunClashCheckCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var uiDoc = commandData.Application.ActiveUIDocument;
        if (uiDoc?.Document is null)
        {
            RevitTaskDialog.Show("ACMV Clash Check", "Open a Revit project before running Clash Check.");
            return Result.Cancelled;
        }

        var doc = uiDoc.Document;
        if (doc.IsFamilyDocument)
        {
            RevitTaskDialog.Show("ACMV Clash Check", "Clash Check is intended for Revit project (.rvt) documents, not family documents.");
            return Result.Cancelled;
        }

        var assemblyDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        var loadedConfig = UserConfigStorage.LoadActiveConfig(assemblyDir, out var configPath);
        if (!loadedConfig.IsValid || loadedConfig.Config is null)
        {
            RevitTaskDialog.Show(
                "ACMV Clash Check - Config Error",
                $"Failed to load config ({configPath}):\n" + string.Join("\n", loadedConfig.Errors));
            return Result.Failed;
        }

        var appConfig = loadedConfig.Config;
        var clashConfig = appConfig.ClashCheck ?? ClashCheckConfig.CreateDefault();

        // 1. Setup dialog
        var links = ClashModelExtractor.ListRevitLinks(doc);
        var hostLevels = ClashModelExtractor.ListHostLevels(doc);
        var activeView = uiDoc.ActiveView;

        using var setupDlg = new ClashSetupDialog(
            clashConfig,
            links,
            hostLevels,
            activeView?.Name ?? "(none)");

        if (setupDlg.ShowDialog() != DialogResult.OK)
            return Result.Cancelled;

        var selectedSideA = setupDlg.GetSelectedSideACategories();
        var selectedSideB = setupDlg.GetSelectedSideBCategories();
        var selectedLinkIds = setupDlg.GetSelectedLinkUniqueIds();
        var selectedLevels = setupDlg.GetSelectedLevelNames();
        var scope = setupDlg.SelectedScope;
        var clearanceMm = setupDlg.ClearanceMm;

        var scopeDesc = scope switch
        {
            ClashScopeKind.ActiveView => activeView?.Name ?? "Active View",
            ClashScopeKind.Levels => string.Join(", ", selectedLevels),
            _ => "Whole Model"
        };

        var unselectedLinks = links.Where(l => !selectedLinkIds.Contains(l.LinkUniqueId)).Select(l => l.FileName).ToList();
        if (!setupDlg.IncludeHostModel)
            unselectedLinks.Insert(0, "Host model");
        if (unselectedLinks.Count > 0)
            scopeDesc += $"; models left out by user: {string.Join(", ", unselectedLinks)}";

        var maxGapMm = Math.Max(0, clearanceMm)
            + 2 * Math.Max(clashConfig.AssumedDuctInsulationMm, clashConfig.AssumedPipeInsulationMm);

        // 2. Extract model data & solids (strictly read-only; no Transaction opened)
        var extracted = ClashModelExtractor.Extract(
            hostDoc: doc,
            activeView: activeView,
            includeHostModel: setupDlg.IncludeHostModel,
            selectedLinkUniqueIds: selectedLinkIds,
            sideACategories: selectedSideA,
            sideBCategories: selectedSideB,
            scope: scope,
            selectedLevelNames: selectedLevels,
            searchMarginMm: maxGapMm);

        // 3. Pre-check (unloaded links, closed worksets, link filenames/dates, grid/level alignment, clearance range)
        var preCheck = ClashPreChecker.RunPreCheck(
            extracted.HostGrids,
            extracted.HostLevels,
            extracted.HostWorksets,
            extracted.SelectedLinks,
            clearanceMm,
            clashConfig);

        using var preCheckDlg = new ClashPreCheckDialog(preCheck);
        if (preCheckDlg.ShowDialog() != DialogResult.OK || !preCheckDlg.ProceedCheck)
            return Result.Cancelled;

        var runOptions = new ClashRunOptions(
            ClearanceMm: clearanceMm,
            ContinueOnMisalignedLinks: preCheckDlg.ContinueOnMisalignedLinks,
            Scope: scope,
            ScopeDescription: scopeDesc,
            Config: clashConfig);

        // 4. Load existing local project clash statuses & run cancelable evaluation
        var statusStore = ClashStatusStorageService.Load(doc);
        var solidEngine = new RevitSolidIntersectionEngine(extracted.SolidsByElementKey, maxGapMm);

        ClashCheckReport report;
        using (var progressDlg = new ClashProgressDialog())
        {
            progressDlg.Show();
            progressDlg.Refresh();

            report = ClashEvaluator.Evaluate(
                sideAElements: extracted.SideAElements,
                sideBElements: extracted.SideBElements,
                preCheck: preCheck,
                options: runOptions,
                hostGrids: extracted.HostGrids,
                geometryResolver: solidEngine.MeasurePair,
                existingStatuses: statusStore,
                cancellationToken: progressDlg.Token,
                progressCallback: progressDlg.ReportProgress);

            progressDlg.Close();
        }

        // 5. Show interactive results window
        var currentUser = !string.IsNullOrWhiteSpace(commandData.Application.Application.Username)
            ? commandData.Application.Application.Username
            : Environment.UserName;

        var exportDir = ResolveExportDirectory(doc, appConfig.Output?.OutputRootSubfolder);

        using var resultsDlg = new ClashResultsDialog(
            report: report,
            statusStore: statusStore,
            currentUserName: currentUser,
            defaultExportDir: exportDir,
            onZoomInClashView: region =>
            {
                var (ok, msg) = ClashViewIsolator.IsolateAndZoom(
                    uiDoc,
                    region,
                    clashConfig.ClashViewName,
                    clashConfig.SectionBoxPaddingMm);

                if (!ok)
                    RevitTaskDialog.Show("ACMV Clash Check", msg);
            },
            onSaveStatusStore: updatedStore =>
            {
                ClashStatusStorageService.Save(doc, updatedStore);
            });

        resultsDlg.ShowDialog();
        return Result.Succeeded;
    }

    private static string ResolveExportDirectory(Document document, string? rootSubfolder)
    {
        var modelDir = !string.IsNullOrWhiteSpace(document.PathName)
            ? Path.GetDirectoryName(document.PathName)
            : null;

        if (string.IsNullOrWhiteSpace(modelDir) || !Directory.Exists(modelDir))
            modelDir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

        var dir = Path.Combine(modelDir, string.IsNullOrWhiteSpace(rootSubfolder) ? "ACMV_Export" : rootSubfolder);
        Directory.CreateDirectory(dir);
        return dir;
    }
}
