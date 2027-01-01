using System.Diagnostics;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using AcmvDoc.Commands;
using AcmvDoc.Core.StartHere;
using AcmvDoc.Dialogs;
using AcmvDoc.Revit.Services;
using AcmvDoc.Revit.UI;

namespace AcmvDoc.Revit.Commands;

/// <summary>
/// Read-only "Start Here" command (opens no transaction).
/// Inspects the open Revit project, shows per-tool readiness and plain-English descriptions,
/// and lets the user save a local sanitized diagnostic report.
/// </summary>
[Transaction(TransactionMode.ReadOnly)]
public sealed class StartHereCommand : SafeCommand
{
    protected override string Title => "ACMV - Start Here";

    protected override Result Run(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var uiDoc = commandData.Application.ActiveUIDocument;
        if (uiDoc is null)
        {
            message = "Open a Revit project before running Start Here.";
            return Result.Cancelled;
        }

        StartHereSnapshot snapshot;
        using (var busy = new BusyWindow(Title))
        {
            busy.Say("Checking the open project, active view, linked models, sheets, systems, and tag families...");
            snapshot = StartHereCollector.Collect(commandData.Application, uiDoc);
        }

        var rows = StartHereEvaluator.Evaluate(snapshot);
        var readyCount = rows.Count(r => r.Status == StartHereStatus.Ready);
        CommandLog.Write(
            $"{Title}: ready={readyCount}/{rows.Count}, view='{snapshot.ActiveView?.Name ?? "(none)"}', "
            + $"hostAcmv={snapshot.HostCounts.WholeModelAcmvTotal}, links={snapshot.LinkCounts.Count}, "
            + $"sheets={snapshot.PrintableSheetCount}, hostSystems={snapshot.HostCounts.TotalSystems}");

        var viewSummary = snapshot.ActiveView is null
            ? "(none)"
            : $"{snapshot.ActiveView.Name} ({snapshot.ActiveView.ViewType}"
              + (snapshot.ActiveView.Scale > 0 ? $", 1:{snapshot.ActiveView.Scale}" : string.Empty)
              + ")";

        var projectFullPath = uiDoc.Document.PathName;
        var userProfilePath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        string SaveReport()
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            var appData = ConfigPathResolver.GetUserConfigDirectory();
            var targetDir = StartHereReportFormatter.ResolveReportDirectory(desktop, docs, appData);

            Directory.CreateDirectory(targetDir);
            var fileName = StartHereReportFormatter.BuildFileName(DateTimeOffset.Now);
            var reportPath = Path.Combine(targetDir, fileName);

            var reportText = StartHereReportFormatter.FormatReport(
                snapshot,
                rows,
                userProfilePath: userProfilePath,
                projectFullPath: projectFullPath);

            File.WriteAllText(reportPath, reportText, Encoding.UTF8);
            CommandLog.Write($"{Title}: saved report '{fileName}' to '{StartHereReportFormatter.SanitizeText(targetDir, userProfilePath)}'");

            try
            {
                Process.Start(new ProcessStartInfo(targetDir) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                CommandLog.Write($"{Title}: could not open report folder: {ex.Message}");
            }

            return reportPath;
        }

        using var dialog = new StartHereDialog(snapshot.ProjectTitle, viewSummary, rows, SaveReport);
        dialog.ShowDialog();
        return Result.Succeeded;
    }
}
