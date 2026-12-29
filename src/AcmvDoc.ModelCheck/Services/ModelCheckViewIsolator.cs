using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using Autodesk.Revit.UI;
using Nice3point.Revit.Extensions;
using AcmvDoc.Core.ClashCheck;
using AcmvDoc.Core.ModelCheck;

namespace AcmvDoc.ModelCheck.Services;

/// <summary>
/// Manages the add-in-owned 3D view ("ACMV_ModelCheck") for section-box zoom and
/// element selection in Revit. Never modifies any user-owned views or model geometry.
/// </summary>
public static class ModelCheckViewIsolator
{
    public static readonly Guid ManagedViewSchemaGuid = new("D4B8E219-5A3C-4E71-9F24-8C6A3D1E5B90");
    private const string SchemaName = "AcmvDocModelCheckView";
    private const string VendorId = "ACMVDOC";
    private const string FieldManagedBy = "ManagedBy";
    private const string ManagedByValue = "AcmvDoc.ModelCheck";

    public static (bool Success, string Message) SelectFinding(UIDocument uiDoc, ModelCheckFinding finding)
    {
        ArgumentNullException.ThrowIfNull(uiDoc);
        ArgumentNullException.ThrowIfNull(finding);

        if (!string.Equals(finding.ModelKey, ClashKeyGenerator.HostModelKey, StringComparison.Ordinal))
        {
            return (false, $"Element {finding.ElementId} belongs to linked model '{finding.ModelDisplayName}'. Revit selection only selects host elements; use Zoom in ACMV_ModelCheck (3D) to inspect linked elements.");
        }

        var ids = new List<ElementId>();
        var primaryId = new ElementId(finding.ElementId);
        if (primaryId.ToElementOrDefault<Element>(uiDoc.Document) is not null)
            ids.Add(primaryId);

        if (finding.SecondaryElementId.HasValue
            && (string.IsNullOrWhiteSpace(finding.SecondaryModelDisplayName)
                || string.Equals(finding.SecondaryModelDisplayName, "Host", StringComparison.OrdinalIgnoreCase)))
        {
            var secId = new ElementId(finding.SecondaryElementId.Value);
            if (secId != primaryId && secId.ToElementOrDefault<Element>(uiDoc.Document) is not null)
                ids.Add(secId);
        }

        if (ids.Count == 0)
            return (false, $"Element {finding.ElementId} could not be found in the active host document.");

        uiDoc.Selection.SetElementIds(ids);
        return (true, $"Selected {ids.Count} element(s) in Revit.");
    }

    public static (bool Success, string Message) IsolateAndZoom(
        UIDocument uiDoc,
        BoundingBoxMm regionMm,
        string viewName,
        double paddingMm)
    {
        ArgumentNullException.ThrowIfNull(uiDoc);
        ArgumentNullException.ThrowIfNull(regionMm);

        var doc = uiDoc.Document;
        var targetName = string.IsNullOrWhiteSpace(viewName) ? "ACMV_ModelCheck" : viewName.Trim();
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
        using (var tx = new Transaction(doc, "Isolate Finding in ACMV_ModelCheck 3D View"))
        {
            tx.Start();
            view3d = FindOrCreateManagedView(doc, targetName);
            if (view3d is null)
            {
                tx.RollBack();
                return (false, $"Could not create dedicated 3D view '{targetName}'.");
            }

            view3d.IsSectionBoxActive = true;
            view3d.SetSectionBox(sectionBox);

            if (tx.Commit() != TransactionStatus.Committed)
                return (false, $"Revit did not commit updates to 3D view '{view3d.Name}'.");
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

    private static View3D? FindOrCreateManagedView(Document doc, string preferredName)
    {
        var schema = GetOrCreateSchema();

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
        builder.SetDocumentation("Tags the dedicated ACMV_ModelCheck 3D view managed by AcmvDoc.ModelCheck.");
        builder.AddSimpleField(FieldManagedBy, typeof(string));
        return builder.Finish();
    }
}
