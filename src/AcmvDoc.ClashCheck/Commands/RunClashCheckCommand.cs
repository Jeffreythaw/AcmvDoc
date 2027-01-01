using System.Reflection;
using System.Windows.Forms;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using AcmvDoc.Commands;
using AcmvDoc.ClashCheck.Services;
using AcmvDoc.ClashCheck.UI;
using AcmvDoc.Core.ClashCheck;
using AcmvDoc.Core.Config;
using AcmvDoc.Core.Export;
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
public sealed class RunClashCheckCommand : SafeCommand
{
    protected override string Title => "ACMV Clash Check";

    protected override Result Run(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var uiDoc = commandData.Application.ActiveUIDocument;
        if (uiDoc?.Document is null)
        {
            message = "Open a Revit project before running Clash Check. No report was made.";
            return Result.Cancelled;
        }

        var doc = uiDoc.Document;
        if (doc.IsFamilyDocument)
        {
            message = "Clash Check works on Revit project (.rvt) files, not family files. No report was made.";
            return Result.Cancelled;
        }

        var assemblyDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        var loadedConfig = UserConfigStorage.LoadActiveConfig(assemblyDir, out var configPath);
        if (!loadedConfig.IsValid || loadedConfig.Config is null)
        {
            CommandLog.Write($"{Title}: invalid config at '{configPath}' ({loadedConfig.Errors.Count} error(s))");
            RevitTaskDialog.Show(
                "ACMV Clash Check - Config Error",
                $"No clash check was run. Fix the configuration errors in {configPath}:\n\n" + string.Join("\n", loadedConfig.Errors));
            return Result.Failed;
        }

        var appConfig = loadedConfig.Config;
        var clashConfig = appConfig.ClashCheck ?? ClashCheckConfig.CreateDefault();

        ClashResultsSession.Close();
        // 1. Setup dialog
        var links = ClashModelExtractor.ListRevitLinks(doc);
        var hostLevels = ClashModelExtractor.ListHostLevels(doc);
        var activeView = uiDoc.ActiveView;

        using var setupDlg = new ClashSetupDialog(
            clashConfig,
            links,
            hostLevels,
            activeView?.Name ?? "(none)",
            () => RevitTaskDialog.Show("Clash self-test", ClashSelfTest.Run()));

        if (setupDlg.ShowDialog() != DialogResult.OK)
            return Result.Cancelled;

        var selectedSideA = setupDlg.GetSelectedSideACategories();
        var selectedSideB = setupDlg.GetSelectedSideBCategories();
        var selectedLinkIds = setupDlg.GetSelectedLinkUniqueIds();
        var selectedLevels = setupDlg.GetSelectedLevelNames();
        var scope = setupDlg.SelectedScope;
        var clearanceMm = setupDlg.ClearanceMm;

        CommandLog.Write(
            $"{Title}: setup scope={scope}, includeHost={setupDlg.IncludeHostModel}, links={selectedLinkIds.Count}/{links.Count}, "
            + $"sideACats={selectedSideA.Count}, sideBCats={selectedSideB.Count}, clearanceMm={clearanceMm:0.#}");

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
        using var progressDlg = new ClashProgressDialog();
        progressDlg.Show();
        progressDlg.Refresh();
        ClashExtractionContext extracted;
        try
        {
            extracted = ClashModelExtractor.Extract(doc, activeView, setupDlg.IncludeHostModel,
                selectedLinkIds, selectedSideA, selectedSideB, scope, selectedLevels, maxGapMm,
                progressDlg.Token, progressDlg.ReportProgress);
        }
        catch (OperationCanceledException) when (progressDlg.Token.IsCancellationRequested)
        {
            message = "Reading cancelled. No report was made.";
            return Result.Cancelled;
        }

        progressDlg.Hide();
        CommandLog.Write(
            $"{Title}: extracted sideA={extracted.SideAElements.Count}, sideB={extracted.SideBElements.Count}, "
            + $"skippedDemolished={extracted.SkippedDemolished}, skippedNonPrimary={extracted.SkippedNonPrimary}");
        scopeDesc += $" | Skipped: {extracted.SkippedDemolished} demolished, {extracted.SkippedNonPrimary} non-primary design option elements";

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
        ClashStatusStore statusStore;
        try { statusStore = ClashStatusStorageService.Load(doc); }
        catch (InvalidDataException ex)
        {
            message = ex.Message;
            return Result.Cancelled;
        }
        var solidEngine = new RevitSolidIntersectionEngine(extracted.SolidsByElementKey, maxGapMm);

        progressDlg.Show();
        progressDlg.Refresh();

        var report = ClashEvaluator.Evaluate(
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

        CommandLog.Write(
            $"{Title}: evaluated confirmed={report.Coverage.ConfirmedCount}, clearance={report.Coverage.ClearanceCount}, "
            + $"uncertain={report.Coverage.UncertainCount}, duplicates={report.Coverage.DuplicateCount}, "
            + $"notChecked={report.NotCheckedItems.Count}, cancelled={report.Coverage.WasCancelled}");

        // 5. Show interactive results window
        var currentUser = !string.IsNullOrWhiteSpace(commandData.Application.Application.Username)
            ? commandData.Application.Application.Username
            : Environment.UserName;

        var exportDir = ExportFolder.Resolve(doc.PathName, appConfig.Output?.OutputRootSubfolder).FolderPath;

        new ClashResultsSession(doc).Show(report, statusStore, currentUser, exportDir,
            clashConfig, commandData.Application.MainWindowHandle);
        return Result.Succeeded;
    }
}
