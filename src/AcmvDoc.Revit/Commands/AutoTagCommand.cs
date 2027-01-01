using System.Reflection;
using System.Windows.Forms;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using AcmvDoc.Commands;
using AcmvDoc.Core.AutoTag;
using AcmvDoc.Dialogs;
using AcmvDoc.Revit.Services;
using AcmvDoc.Revit.UI;
using RevitTaskDialog = Autodesk.Revit.UI.TaskDialog;

namespace AcmvDoc.Revit.Commands;

[Transaction(TransactionMode.Manual)]
public sealed class AutoTagCommand : SafeCommand
{
    protected override string Title => "ACMV - Auto Tag";

    protected override Result Run(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var uiDoc = commandData.Application.ActiveUIDocument;
        if (uiDoc is null)
        {
            message = "Open a Revit project and a floor plan, ceiling plan, section, or elevation view before running Auto Tag.";
            return Result.Cancelled;
        }

        var doc = uiDoc.Document;
        if (doc.IsFamilyDocument)
        {
            message = "Auto Tag works on Revit project (.rvt) files, not family files. No changes were made.";
            return Result.Cancelled;
        }

        var activeView = uiDoc.ActiveView;
        if (!AutoTagService.ValidateActiveView(activeView, out var viewReason))
        {
            message = viewReason;
            return Result.Cancelled;
        }

        if (!AutoTagService.CheckViewEditable(doc, activeView, out var wsReason))
        {
            message = wsReason;
            return Result.Cancelled;
        }

        var assemblyDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        var prefsPath = AutoTagPreferencesStore.GetFilePath(assemblyDir);
        var prefs = AutoTagPreferencesStore.Load(prefsPath);

        var currentSelection = uiDoc.Selection.GetElementIds();
        AutoTagViewScan scan;
        using (var busy = new BusyWindow(Title))
        {
            busy.Say("Scanning active view (open model and loaded links) for ACMV elements and loaded tags...");
            scan = AutoTagService.ScanView(doc, activeView, currentSelection, busy.Say);
        }

        CommandLog.Write($"{Title}: scanned view='{activeView.Name}', visible={scan.AllInputs.Count}, models={scan.Models.Count}, linkNotes={scan.LinkNotes.Count}");

        if (scan.AllInputs.Count == 0)
        {
            var notes = scan.LinkNotes.Count > 0
                ? "\n\nNotes:\n- " + string.Join("\n- ", scan.LinkNotes)
                : string.Empty;
            message = $"No visible ACMV elements were found in '{activeView.Name}' (checked the open model and loaded Revit links).{notes}";
            return Result.Cancelled;
        }

        if (scan.AllInputs.All(i => i.AlreadyTagged))
        {
            var notes = scan.LinkNotes.Count > 0
                ? "\n\nNotes:\n- " + string.Join("\n- ", scan.LinkNotes)
                : string.Empty;
            message = $"All {scan.AllInputs.Count} visible ACMV element(s) in '{activeView.Name}' are already tagged in this view.{notes}";
            return Result.Cancelled;
        }

        var rows = AutoTagService.BuildDialogRows(scan, prefs);

        IReadOnlyList<AutoTagCategoryChoice> selectedChoices;
        IReadOnlySet<long> selectedModelIds;
        bool selectedOnly;
        using (var dialog = new AutoTagDialog(
            activeView.Name,
            rows,
            scan.SelectedHostKeys.Count,
            scan.Models,
            scan.LinkNotes))
        {
            if (dialog.ShowDialog() != DialogResult.OK || dialog.SelectedChoices.Count == 0)
                return Result.Cancelled;

            selectedChoices = dialog.SelectedChoices;
            selectedModelIds = dialog.SelectedModelIds;
            selectedOnly = dialog.SelectedElementsOnly;

            foreach (var (cat, isChecked) in dialog.RowCheckedStates)
                prefs.CategoryEnabled[AutoTagCatalog.Get(cat).Key] = isChecked;

            foreach (var (cat, tagKey) in dialog.RowSelectedTagKeys)
                prefs.SelectedTagTypeByCategory[AutoTagCatalog.Get(cat).Key] = tagKey;

            AutoTagPreferencesStore.Save(prefsPath, prefs);
        }

        CommandLog.Write($"{Title}: view='{activeView.Name}', categories={selectedChoices.Count}, models={selectedModelIds.Count}, selectedOnly={selectedOnly}");

        AutoTagExecutionResult result;
        using (var busy = new BusyWindow(Title))
        {
            busy.Say("Starting Auto Tag...");
            result = AutoTagService.Execute(doc, scan, selectedChoices, selectedOnly, selectedModelIds, busy.Say);
        }

        if (result.CreatedTagIds.Count > 0)
        {
            try
            {
                uiDoc.Selection.SetElementIds(result.CreatedTagIds.ToList());
            }
            catch (Exception ex)
            {
                CommandLog.Write($"{Title}: could not select newly placed tags: {ex.Message}");
            }
        }

        var summaryText = AutoTagSummaryFormatter.Format(result.Summary);
        CommandLog.Write($"{Title}: added={result.Summary.TotalAdded}, blank={result.Summary.TotalBlank}, partlyBlank={result.Summary.TotalPartlyBlank}, checkPos={result.Summary.CheckPositionCount}, failed={result.Summary.FailedCount}");
        RevitTaskDialog.Show(Title, summaryText);
        return Result.Succeeded;
    }
}
