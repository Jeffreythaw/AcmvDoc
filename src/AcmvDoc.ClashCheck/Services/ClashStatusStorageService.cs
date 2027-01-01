using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using AcmvDoc.Core.ClashCheck;

namespace AcmvDoc.ClashCheck.Services;

/// <summary>
/// Persists clash review statuses (New / Reviewed / Accepted, local username, timestamp, reason,
/// and geometry snapshot) strictly inside the active Revit project's ProjectInformation element
/// via Extensible Storage. Never transmits reviewer names or clash records outside the project.
/// </summary>
public static class ClashStatusStorageService
{
    public static readonly Guid SchemaGuid = new("7B2E9D44-3C1A-4F8B-A5E6-1D8C4F7B9A32");
    public const string SchemaName = "AcmvDocClashStatusStore";
    public const string VendorId = "ACMVDOC";
    private const string FieldJson = "StatusStoreJson";

    public static ClashStatusStore Load(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var schema = Schema.Lookup(SchemaGuid);
        if (schema is null)
            return new ClashStatusStore();

        var projectInfo = document.ProjectInformation;
        if (projectInfo is null)
            return new ClashStatusStore();

        var entity = projectInfo.GetEntity(schema);
        if (!entity.IsValid())
            return new ClashStatusStore();

        var json = entity.Get<string>(FieldJson);
        return ClashStatusManager.Deserialize(json);
    }

    public static void Save(Document document, ClashStatusStore expected, ClashStatusStore store)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(store);

        var projectInfo = document.ProjectInformation
            ?? throw new InvalidOperationException("Document ProjectInformation element is unavailable.");

        var current = Load(document);
        if (current.Entries.Count != expected.Entries.Count ||
            current.Entries.Any(pair => !expected.Entries.TryGetValue(pair.Key, out var previous) || previous != pair.Value))
            throw new InvalidOperationException("Review history changed. Run Clash Check again before saving.");
        var json = ClashStatusManager.Serialize(store);

        using var tx = new Transaction(document, "Save ACMV Clash Check Statuses");
        tx.Start();

        var schema = GetOrCreateSchema();
        var entity = new Entity(schema);
        entity.Set(FieldJson, json);
        projectInfo.SetEntity(entity);

        if (tx.Commit() != TransactionStatus.Committed)
            throw new InvalidOperationException("Revit did not save the status. Project Information may be in use by another user.");
    }

    private static Schema GetOrCreateSchema()
    {
        var existing = Schema.Lookup(SchemaGuid);
        if (existing is not null)
            return existing;

        var builder = new SchemaBuilder(SchemaGuid);
        builder.SetSchemaName(SchemaName);
        builder.SetVendorId(VendorId);
        builder.SetReadAccessLevel(AccessLevel.Public);
        builder.SetWriteAccessLevel(AccessLevel.Public);
        builder.SetDocumentation("Stores local ACMV Clash Check review statuses inside the project file.");
        builder.AddSimpleField(FieldJson, typeof(string));

        return builder.Finish();
    }
}
