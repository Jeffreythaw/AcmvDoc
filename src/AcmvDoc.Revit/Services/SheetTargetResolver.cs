using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Nice3point.Revit.Extensions;

namespace AcmvDoc.Revit.Services;

/// <summary>
/// Resolves target views and sheets from the active Revit selection or document
/// using Nice3point.Revit.Extensions native FilteredElementCollector helpers.
/// </summary>
public static class SheetTargetResolver
{
    public static IReadOnlyList<ViewSheet> ResolveTargetSheets(UIDocument uiDocument, out bool all)
    {
        all = false;
        ArgumentNullException.ThrowIfNull(uiDocument);
        var document = uiDocument.Document;

        var selectedIds = uiDocument.Selection.GetElementIds();
        if (selectedIds.Count > 0)
        {
            var selectedSheets = new List<ViewSheet>();
            foreach (var id in selectedIds)
            {
                var sheet = id.ToElementOrDefault<ViewSheet>(document);
                if (sheet is not null && !sheet.IsPlaceholder)
                    selectedSheets.Add(sheet);
            }

            if (selectedSheets.Count > 0)
            {
                selectedSheets.Sort((a, b) => string.Compare(a.SheetNumber, b.SheetNumber, StringComparison.OrdinalIgnoreCase));
                return selectedSheets;
            }
        }

        if (uiDocument.ActiveView is ViewSheet activeSheet && !activeSheet.IsPlaceholder)
        {
            return [activeSheet];
        }

        all = true;
        var allSheets = document.CollectElements()
            .OfClass<ViewSheet>()
            .ToElements();

        var printableSheets = new List<ViewSheet>();
        foreach (var element in allSheets)
        {
            if (element is ViewSheet sheet && !sheet.IsPlaceholder)
                printableSheets.Add(sheet);
        }

        printableSheets.Sort((a, b) => string.Compare(a.SheetNumber, b.SheetNumber, StringComparison.OrdinalIgnoreCase));
        return printableSheets;
    }

    public static IReadOnlyList<View> ResolveTargetViewsForTemplate(
        UIDocument uiDocument,
        bool fallbackToFloorAndCeilingPlans, out bool all)
    {
        all = false;
        ArgumentNullException.ThrowIfNull(uiDocument);
        var document = uiDocument.Document;

        var viewsById = new Dictionary<ElementId, View>();

        void TryAddView(View? candidate)
        {
            if (candidate is null || candidate.IsTemplate)
                return;

            if (candidate.ViewType is ViewType.FloorPlan or ViewType.CeilingPlan or ViewType.EngineeringPlan or ViewType.Section or ViewType.Elevation)
            {
                viewsById.TryAdd(candidate.Id, candidate);
            }
        }

        var selectedIds = uiDocument.Selection.GetElementIds();
        foreach (var id in selectedIds)
        {
            var elem = id.ToElementOrDefault<Element>(document);
            switch (elem)
            {
                case ViewSheet sheet:
                    foreach (var placedViewId in sheet.GetAllPlacedViews())
                        TryAddView(placedViewId.ToElementOrDefault<View>(document));
                    break;
                case Viewport viewport:
                    TryAddView(viewport.ViewId.ToElementOrDefault<View>(document));
                    break;
                case View view:
                    TryAddView(view);
                    break;
            }
        }

        if (viewsById.Count > 0)
            return viewsById.Values.ToList();

        if (uiDocument.ActiveView is ViewSheet activeSheet)
        {
            foreach (var placedViewId in activeSheet.GetAllPlacedViews())
                TryAddView(placedViewId.ToElementOrDefault<View>(document));

            if (viewsById.Count > 0)
                return viewsById.Values.ToList();
        }
        else if (uiDocument.ActiveView is View activeView && !activeView.IsTemplate)
        {
            TryAddView(activeView);
            if (viewsById.Count > 0)
                return viewsById.Values.ToList();
        }

        if (!fallbackToFloorAndCeilingPlans)
            return Array.Empty<View>();

        all = true;
        var planViews = document.CollectElements()
            .OfClass<ViewPlan>()
            .ToElements();

        foreach (var element in planViews)
        {
            if (element is ViewPlan plan && !plan.IsTemplate &&
                (plan.ViewType is ViewType.FloorPlan or ViewType.CeilingPlan or ViewType.EngineeringPlan))
            {
                viewsById.TryAdd(plan.Id, plan);
            }
        }

        return viewsById.Values.ToList();
    }

    public static bool ConfirmAll(string question) =>
        new TaskDialog("ACMV - Confirm scope")
        {
            MainInstruction = question,
            CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
            DefaultButton = TaskDialogResult.No
        }.Show() == TaskDialogResult.Yes;

    public static string ReadSheetRevision(ViewSheet sheet)
    {
        var revParam = sheet.FindParameter(BuiltInParameter.SHEET_CURRENT_REVISION);
        var rev = revParam?.AsString();
        return string.IsNullOrWhiteSpace(rev) ? "R0" : rev.Trim();
    }
}
