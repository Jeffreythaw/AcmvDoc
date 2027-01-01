using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using Autodesk.Revit.UI;
using Nice3point.Revit.Extensions;
using AcmvDoc.Core.ClashCheck;

namespace AcmvDoc.ClashCheck.Services;

/// <summary>
/// Isolates a clash or duplicate region in a dedicated add-in-owned 3D view ("ACMV_Clash")
/// using a padded SectionBox. Never modifies any user-owned 3D, plan, or section views.
/// </summary>
public static class ClashViewIsolator
{
    public static readonly Guid ManagedViewSchemaGuid = new("E9A4C611-2D7F-4B9E-8C53-6F1A9E3B2D74");
    private const string SchemaName = "AcmvDocClashView";
    private const string VendorId = "ACMVDOC";
    private const string FieldManagedBy = "ManagedBy";
    private const string ManagedByValue = "AcmvDoc.ClashCheck";

    public static (bool Success, string Message) IsolateAndZoom(
        UIDocument uiDoc,
        BoundingBoxMm regionMm,
        string viewName,
        double paddingMm,
        ClashElementSnapshot[] sideA,
        ClashElementSnapshot[] sideB)
    {
        ArgumentNullException.ThrowIfNull(uiDoc);
        ArgumentNullException.ThrowIfNull(regionMm);

        var doc = uiDoc.Document;
        var targetName = string.IsNullOrWhiteSpace(viewName) ? "ACMV_Clash" : viewName.Trim();
        var padded = regionMm.Expand(Math.Max(100.0, paddingMm));

        var sectionBox = new BoundingBoxXYZ
        {
            Min = new XYZ(
                padded.MinX.FromMillimeters(),
                padded.MinY.FromMillimeters(),
                padded.MinZ.FromMillimeters()),
            Max = new XYZ(
                padded.MaxX.FromMillimeters(),
                padded.MaxY.FromMillimeters(),
                padded.MaxZ.FromMillimeters())
        };

        ElementId[] Hosts(ClashElementSnapshot[] side) => side
            .Where(e => e.ModelKey == ClashKeyGenerator.HostModelKey)
            .Select(e => doc.GetElement(e.UniqueId)?.Id ??
                throw new InvalidOperationException($"Element {e.ElementId} is missing. Run the check again."))
            .Distinct().ToArray();
        var red = Hosts(sideA);
        var blue = Hosts(sideB).Except(red).ToArray();
        var selected = red.Concat(blue).ToList();
        var links = sideA.Concat(sideB).Where(e => e.ModelKey != ClashKeyGenerator.HostModelKey)
            .Select(e => $"{doc.GetElement(e.ModelKey)?.Name ?? e.ModelDisplayName} ElementId {e.ElementId}").Distinct().ToArray();
        var linked = links.Length == 0 ? "" : " Linked elements cannot be coloured: " + string.Join(", ", links);

        View3D? view3d;
        using (var tx = new Transaction(doc, "Isolate Clash in ACMV_Clash 3D View"))
        {
            tx.Start();
            view3d = FindOrCreateManagedClashView(doc, targetName);
            if (view3d is null)
            {
                tx.RollBack();
                return (false, $"Could not create dedicated 3D view '{targetName}'.");
            }

            view3d.IsSectionBoxActive = true;
            view3d.SetSectionBox(sectionBox);
            ColourHosts(doc, view3d, red, blue, selected);
            if (tx.Commit() != TransactionStatus.Committed)
                return (false, "Revit did not save the clash view.");
        }

        try
        {
            if (uiDoc.ActiveView.Id != view3d.Id) uiDoc.ActiveView = view3d;
            uiDoc.Selection.SetElementIds(selected);
            var uiView = uiDoc.GetOpenUIViews().FirstOrDefault(v => v.ViewId == view3d.Id);
            if (uiView is null) throw new InvalidOperationException("Open the clash view and try again.");
            uiView.ZoomToFit();
        }
        catch (Exception ex)
        {
            return (false, $"Could not finish zoom: {ex.Message}{linked}");
        }

        return (true, $"{view3d.Name}: host A red, B blue.{linked}");
    }

    private static void ColourHosts(Document doc, View3D view, ElementId[] red, ElementId[] blue, List<ElementId> selected)
    {
        // Keep the last selection on the managed view so it can be cleared even after reopening the file.
        var id = new Guid("D4ECD6AC-310E-4525-B180-E87E0F50B80B");
        var schema = Schema.Lookup(id);
        if (schema is null)
        {
            using var builder = new SchemaBuilder(id);
            builder.SetSchemaName("AcmvDocClashHighlights");
            builder.SetReadAccessLevel(AccessLevel.Public);
            builder.SetWriteAccessLevel(AccessLevel.Public);
            builder.AddArrayField("Hosts", typeof(ElementId));
            schema = builder.Finish();
        }

        var previous = view.GetEntity(schema);
        using var clear = new OverrideGraphicSettings();
        if (previous.IsValid())
            foreach (var old in previous.Get<IList<ElementId>>("Hosts"))
                if (doc.GetElement(old) != null) view.SetElementOverrides(old, clear);

        var fill = doc.CollectElements().OfClass<FillPatternElement>().ToElements()
            .OfType<FillPatternElement>().FirstOrDefault(f => f.GetFillPattern().IsSolidFill);
        void Paint(ElementId[] ids, Autodesk.Revit.DB.Color colour)
        {
            using var settings = new OverrideGraphicSettings();
            settings.SetProjectionLineColor(colour).SetCutLineColor(colour);
            if (fill != null)
                settings.SetSurfaceForegroundPatternId(fill.Id).SetSurfaceForegroundPatternColor(colour)
                    .SetCutForegroundPatternId(fill.Id).SetCutForegroundPatternColor(colour);
            foreach (var host in ids) view.SetElementOverrides(host, settings);
        }
        Paint(red, new(230, 30, 30));
        Paint(blue, new(30, 90, 240));
        var current = new Entity(schema);
        current.Set<IList<ElementId>>("Hosts", selected);
        view.SetEntity(current);
    }

    private static View3D? FindOrCreateManagedClashView(Document doc, string preferredName)
    {
        var schema = GetOrCreateSchema();

        // 1. Prefer an existing 3D view explicitly owned by AcmvDoc.ClashCheck
        var existing3DViews = doc.CollectElements()
            .OfClass<View3D>()
            .ToElements()
            .OfType<View3D>()
            .Where(v => !v.IsTemplate)
            .ToList();

        foreach (var v in existing3DViews)
        {
            var entity = v.GetEntity(schema);
            if (entity.IsValid() && string.Equals(entity.Get<string>(FieldManagedBy), ManagedByValue, StringComparison.Ordinal))
                return v;
        }

        // 2. Choose a safe name that does NOT collide with an existing user-owned view
        var existingNames = existing3DViews
            .Select(v => v.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var candidateName = preferredName;
        var suffix = 1;
        while (existingNames.Contains(candidateName))
        {
            candidateName = $"{preferredName}_AddIn{suffix}";
            suffix++;
        }

        var vft = doc.CollectElements()
            .OfClass<ViewFamilyType>()
            .ToElements()
            .OfType<ViewFamilyType>()
            .FirstOrDefault(t => t.ViewFamily == ViewFamily.ThreeDimensional);

        if (vft is null)
            return null;

        var created = View3D.CreateIsometric(doc, vft.Id);
        created.Name = candidateName;

        // Tag as add-in-managed so future zooms reuse only this view and never modify user views
        var stamp = new Entity(schema);
        stamp.Set(FieldManagedBy, ManagedByValue);
        created.SetEntity(stamp);

        return created;
    }

    private static Schema GetOrCreateSchema()
    {
        var existing = Schema.Lookup(ManagedViewSchemaGuid);
        if (existing is not null)
            return existing;

        var builder = new SchemaBuilder(ManagedViewSchemaGuid);
        builder.SetSchemaName(SchemaName);
        builder.SetVendorId(VendorId);
        builder.SetReadAccessLevel(AccessLevel.Public);
        builder.SetWriteAccessLevel(AccessLevel.Public);
        builder.SetDocumentation("Tags the dedicated ACMV_Clash 3D view managed by AcmvDoc.ClashCheck.");
        builder.AddSimpleField(FieldManagedBy, typeof(string));
        return builder.Finish();
    }
}
