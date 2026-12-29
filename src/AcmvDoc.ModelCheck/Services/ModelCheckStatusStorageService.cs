using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using AcmvDoc.Core.ModelCheck;

namespace AcmvDoc.ModelCheck.Services;

/// <summary>
/// Persists ACMV Model Check review statuses (New / Reviewed / Accepted, local username,
/// timestamp, reason, and measured-value signature) strictly inside ProjectInformation
/// via Extensible Storage using a dedicated schema GUID.
/// </summary>
public static class ModelCheckStatusStorageService
{
    public static readonly Guid SchemaGuid = new("9F1C4E72-6B8A-4D25-A3E9-5D7B2C8F1A46");
    public const string SchemaName = "AcmvDocModelCheckStatusStore";
    public const string VendorId = "ACMVDOC";
    private const string FieldJson = "StatusStoreJson";

    public static ModelCheckStatusStore Load(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var schema = Schema.Lookup(SchemaGuid);
        if (schema is null)
            return new ModelCheckStatusStore();

        var projectInfo = document.ProjectInformation;
        if (projectInfo is null)
            return new ModelCheckStatusStore();

        var entity = projectInfo.GetEntity(schema);
        if (!entity.IsValid())
            return new ModelCheckStatusStore();

        var json = entity.Get<string>(FieldJson);
        return ModelCheckStatusManager.Deserialize(json);
    }

    public static void Save(Document document, ModelCheckStatusStore store)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(store);

        var projectInfo = document.ProjectInformation
            ?? throw new InvalidOperationException("Document ProjectInformation element is unavailable.");

        var json = ModelCheckStatusManager.Serialize(store);

        using var tx = new Transaction(document, "Save ACMV Model Check Statuses");
        tx.Start();

        var schema = GetOrCreateSchema();
        var entity = new Entity(schema);
        entity.Set(FieldJson, json);
        projectInfo.SetEntity(entity);

        if (tx.Commit() != TransactionStatus.Committed)
            throw new InvalidOperationException("Revit did not commit the status update. Project Information may be in use by another user.");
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
        builder.SetDocumentation("Stores local ACMV Model Check review statuses inside the project file.");
        builder.AddSimpleField(FieldJson, typeof(string));

        return builder.Finish();
    }
}
