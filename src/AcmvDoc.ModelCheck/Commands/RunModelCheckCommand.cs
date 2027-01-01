using System.Reflection;
using System.Windows.Forms;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using AcmvDoc.Commands;
using AcmvDoc.Core.Config;
using AcmvDoc.Core.Export;
using AcmvDoc.Core.ModelCheck;
using AcmvDoc.Core.Models;
using AcmvDoc.ModelCheck.Services;
using AcmvDoc.ModelCheck.UI;
using RevitTaskDialog = Autodesk.Revit.UI.TaskDialog;

namespace AcmvDoc.ModelCheck.Commands;

/// <summary>
/// Main Revit command for ACMV Model Check (report-only).
/// Runs setup -> read-only snapshot extraction -> cancelable Core rule evaluation ->
/// interactive results dialog with per-rule coverage first, grouping by rule+type,
/// select/zoom in ACMV_ModelCheck, local Extensible Storage status persistence, and formula-safe CSV export.
/// Never edits, moves, or auto-fixes model elements.
/// </summary>
[Transaction(TransactionMode.Manual)]
public sealed class RunModelCheckCommand : SafeCommand
{
    protected override string Title => "ACMV Model Check";

    protected override Result Run(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var uiDoc = commandData.Application.ActiveUIDocument;
        if (uiDoc?.Document is null)
        {
            message = "Open a Revit project before running Model Check. No report was made.";
            return Result.Cancelled;
        }

        var doc = uiDoc.Document;
        if (doc.IsFamilyDocument)
        {
            message = "Model Check works on Revit project (.rvt) files, not family files. No report was made.";
            return Result.Cancelled;
        }

        var assemblyDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        var loadedConfig = UserConfigStorage.LoadActiveConfig(assemblyDir, out var configPath);
        if (!loadedConfig.IsValid || loadedConfig.Config is null)
        {
            CommandLog.Write($"{Title}: invalid config at '{configPath}' ({loadedConfig.Errors.Count} error(s))");
            RevitTaskDialog.Show(
                "ACMV Model Check - Config Error",
                $"No model check was run. Fix the configuration errors in {configPath}:\n\n" + string.Join("\n", loadedConfig.Errors));
            return Result.Failed;
        }

        var appConfig = loadedConfig.Config;
        var checkConfig = appConfig.ModelCheck ?? ModelCheckConfig.CreateDefault();

        // 1. Setup dialog
        var links = ModelCheckExtractor.ListRevitLinks(doc);
        var hostLevels = ModelCheckExtractor.ListHostLevels(doc);
        var planViews = ModelCheckExtractor.ListHostPlanViews(doc);
        var activeView = uiDoc.ActiveView;

        using var setupDlg = new ModelCheckSetupDialog(
            checkConfig,
            links,
            hostLevels,
            planViews,
            activeView?.Name ?? "(none)");

        if (setupDlg.ShowDialog() != DialogResult.OK)
            return Result.Cancelled;

        var enabledRules = setupDlg.GetSelectedRules();
        var selectedLinkIds = setupDlg.GetSelectedLinkUniqueIds();
        var selectedLevels = setupDlg.GetSelectedLevelNames();
        var selectedPlanViewIds = setupDlg.GetSelectedPlanViewIds();
        var scope = setupDlg.SelectedScope;

        CommandLog.Write(
            $"{Title}: setup scope={scope}, rules={enabledRules.Count}, includeHost={setupDlg.IncludeHostModel}, "
            + $"links={selectedLinkIds.Count}/{links.Count}, tagPlanViews={selectedPlanViewIds.Count}");

        var scopeDesc = scope switch
        {
            ModelCheckScopeKind.ActiveView => activeView?.Name ?? "Active View",
            ModelCheckScopeKind.Levels => string.Join(", ", selectedLevels),
            _ => "Whole Model"
        };

        var includedModels = new List<string>();
        if (setupDlg.IncludeHostModel)
            includedModels.Add("Host");
        includedModels.AddRange(links.Where(l => selectedLinkIds.Contains(l.LinkUniqueId)).Select(l => l.FileName));
        scopeDesc += $" | Models: {string.Join(", ", includedModels)}";

        // 2. Read-only extraction & cancelable evaluation
        ModelCheckStatusStore statusStore;
        try
        {
            statusStore = ModelCheckStatusStorageService.Load(doc);
        }
        catch (InvalidDataException ex)
        {
            message = $"Saved Model Check review history is damaged and could not be read ({ex.Message}). No report was made.";
            return Result.Cancelled;
        }

        var runOptions = new ModelCheckRunOptions(
            EnabledRules: enabledRules,
            Scope: scope,
            ScopeDescription: scopeDesc,
            Config: checkConfig);

        ModelCheckReport report;
        using (var progressDlg = new ModelCheckProgressDialog())
        {
            progressDlg.Show();
            progressDlg.ReportProgress(0, 1, "Extracting read-only element snapshots...");

            var extracted = ModelCheckExtractor.Extract(
                hostDoc: doc,
                activeView: activeView,
                includeHostModel: setupDlg.IncludeHostModel,
                selectedLinkUniqueIds: selectedLinkIds,
                scope: scope,
                selectedLevelNames: selectedLevels,
                selectedPlanViewIds: selectedPlanViewIds,
                config: checkConfig);

            CommandLog.Write(
                $"{Title}: extracted elements={extracted.Elements.Count}, preNotChecked={extracted.PreExistingNotChecked.Count}, "
                + $"skippedDemolished={extracted.SkippedDemolishedCount}, skippedNonPrimary={extracted.SkippedNonPrimaryDesignOptionCount}");

            report = ModelCheckEvaluator.Evaluate(
                input: extracted,
                options: runOptions,
                existingStatuses: statusStore,
                cancellationToken: progressDlg.Token,
                progressCallback: progressDlg.ReportProgress);

            progressDlg.Close();
        }

        CommandLog.Write(
            $"{Title}: evaluated elements={report.Coverage.TotalElementsInScope}, errors={report.Coverage.ErrorCount}, "
            + $"warnings={report.Coverage.WarningCount}, uncertain={report.Coverage.UncertainCount}, "
            + $"notChecked={report.NotCheckedItems.Count}, cancelled={report.Coverage.WasCancelled}");

        // 3. Interactive results window
        var currentUser = !string.IsNullOrWhiteSpace(commandData.Application.Application.Username)
            ? commandData.Application.Application.Username
            : Environment.UserName;

        var exportDir = ExportFolder.Resolve(doc.PathName, appConfig.Output?.OutputRootSubfolder).FolderPath;

        using var resultsDlg = new ModelCheckResultsDialog(
            report: report,
            statusStore: statusStore,
            currentUserName: currentUser,
            defaultExportDir: exportDir,
            onSelectFinding: finding =>
            {
                var (ok, msg) = ModelCheckViewIsolator.SelectFinding(uiDoc, finding);
                if (!ok)
                    throw new InvalidOperationException(msg);
            },
            onZoomInCheckView: region =>
            {
                var (ok, msg) = ModelCheckViewIsolator.IsolateAndZoom(
                    uiDoc,
                    region,
                    checkConfig.CheckViewName,
                    checkConfig.SectionBoxPaddingMm);
                if (!ok)
                    throw new InvalidOperationException(msg);
            },
            onSaveStatusStore: updatedStore =>
            {
                ModelCheckStatusStorageService.Save(doc, updatedStore);
            });

        resultsDlg.ShowDialog();
        return Result.Succeeded;
    }
}
