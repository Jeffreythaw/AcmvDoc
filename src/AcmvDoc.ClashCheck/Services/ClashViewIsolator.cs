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
        double paddingMm)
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
            if (tx.Commit() != TransactionStatus.Committed)
                return (false, "Revit did not save the clash view.");
        }

        try
        {
            uiDoc.ActiveView = view3d;
            var uiView = uiDoc.GetOpenUIViews().FirstOrDefault(v => v.ViewId == view3d.Id);
            uiView?.ZoomToFit();
        }
        catch (Exception ex)
        {
            return (true, $"Updated '{view3d.Name}' section box, but could not auto-zoom: {ex.Message}");
        }

        return (true, $"Isolated in dedicated 3D view '{view3d.Name}'.");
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
