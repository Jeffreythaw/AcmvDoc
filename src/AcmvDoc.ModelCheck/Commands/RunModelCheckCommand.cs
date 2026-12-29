using System.Reflection;
using System.Windows.Forms;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using AcmvDoc.Core.Config;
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
public sealed class RunModelCheckCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var uiDoc = commandData.Application.ActiveUIDocument;
        if (uiDoc?.Document is null)
        {
            RevitTaskDialog.Show("ACMV Model Check", "Open a Revit project before running Model Check.");
            return Result.Cancelled;
        }

        var doc = uiDoc.Document;
        if (doc.IsFamilyDocument)
        {
            RevitTaskDialog.Show("ACMV Model Check", "Model Check is intended for Revit project (.rvt) documents, not family documents.");
            return Result.Cancelled;
        }

        var assemblyDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        var loadedConfig = UserConfigStorage.LoadActiveConfig(assemblyDir, out var configPath);
        if (!loadedConfig.IsValid || loadedConfig.Config is null)
        {
            RevitTaskDialog.Show(
                "ACMV Model Check - Config Error",
                $"Failed to load config ({configPath}):\n" + string.Join("\n", loadedConfig.Errors));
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
        var statusStore = ModelCheckStatusStorageService.Load(doc);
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

            report = ModelCheckEvaluator.Evaluate(
                input: extracted,
                options: runOptions,
                existingStatuses: statusStore,
                cancellationToken: progressDlg.Token,
                progressCallback: progressDlg.ReportProgress);

            progressDlg.Close();
        }

        // 3. Interactive results window
        var currentUser = !string.IsNullOrWhiteSpace(commandData.Application.Application.Username)
            ? commandData.Application.Application.Username
            : Environment.UserName;

        var exportDir = ResolveExportDirectory(doc, appConfig.Output?.OutputRootSubfolder);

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
