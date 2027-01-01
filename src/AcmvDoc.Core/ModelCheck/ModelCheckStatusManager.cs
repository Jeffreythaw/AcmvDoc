using System.Text.Json;

namespace AcmvDoc.Core.ModelCheck;

/// <summary>
/// Manages persistent model check review status (New / Reviewed / Accepted),
/// enforces mandatory reasons for Accepted findings, serializes to/from project-local JSON,
/// and automatically resets status to New when measured values change.
/// </summary>
public static class ModelCheckStatusManager
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static string Serialize(ModelCheckStatusStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        return JsonSerializer.Serialize(store, JsonOptions);
    }

    public static ModelCheckStatusStore Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new ModelCheckStatusStore();

        try
        {
            var store = JsonSerializer.Deserialize<ModelCheckStatusStore>(json, JsonOptions);
            if (store is null)
                return new ModelCheckStatusStore();

            store.Entries ??= new Dictionary<string, ModelCheckStatusRecord>(StringComparer.Ordinal);
            return store;
        }
        catch (JsonException)
        {
            return new ModelCheckStatusStore();
        }
    }

    public static (bool Success, string? ErrorMessage) ValidateStatusUpdate(
        ModelCheckReviewStatus newStatus,
        string? reason,
        string? updatedBy)
    {
        if (newStatus == ModelCheckReviewStatus.Accepted && string.IsNullOrWhiteSpace(reason))
            return (false, "A reason is required when marking a finding as Accepted.");

        if (newStatus != ModelCheckReviewStatus.New && string.IsNullOrWhiteSpace(updatedBy))
            return (false, "Reviewer user name is required.");

        return (true, null);
    }

    public static ModelCheckStatusRecord UpsertStatus(
        ModelCheckStatusStore store,
        ModelCheckFinding finding,
        ModelCheckReviewStatus newStatus,
        string updatedBy,
        string? reason,
        DateTimeOffset timestampUtc)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(finding);

        var (ok, err) = ValidateStatusUpdate(newStatus, reason, updatedBy);
        if (!ok)
            throw new ArgumentException(err, nameof(reason));

        var record = new ModelCheckStatusRecord(
            FindingKey: finding.FindingKey,
            Status: newStatus,
            UpdatedBy: (updatedBy ?? string.Empty).Trim(),
            UpdatedAtUtc: timestampUtc,
            Reason: (reason ?? string.Empty).Trim(),
            MeasuredSignature: finding.MeasuredSignature);

        store.Entries[finding.FindingKey] = record;
        return record;
    }

    public static (ModelCheckReviewStatus Status, bool WasReset, string UpdatedBy, DateTimeOffset? UpdatedAtUtc, string Reason) ResolveForFinding(
        ModelCheckStatusStore? store,
        string findingKey,
        string currentMeasuredSignature)
    {
        if (store is null || !store.Entries.TryGetValue(findingKey, out var stored))
            return (ModelCheckReviewStatus.New, false, string.Empty, null, string.Empty);

        if (stored.Status != ModelCheckReviewStatus.New
            && !string.Equals(stored.MeasuredSignature, currentMeasuredSignature, StringComparison.Ordinal))
        {
            return (
                ModelCheckReviewStatus.New,
                true,
                stored.UpdatedBy,
                stored.UpdatedAtUtc,
                $"Auto-reset to New (previous {stored.Status} by {stored.UpdatedBy} invalidated by measured value change).");
        }

        return (stored.Status, false, stored.UpdatedBy, stored.UpdatedAtUtc, stored.Reason);
    }

    public static void SaveStatuses(ModelCheckStatusStore store, IEnumerable<ModelCheckFinding> findings,
        ModelCheckReviewStatus status, string user, string reason, DateTimeOffset time,
        Action<ModelCheckStatusStore> save)
    {
        var pending = new ModelCheckStatusStore
        {
            SchemaVersion = store.SchemaVersion,
            Entries = new(store.Entries, store.Entries.Comparer)
        };
        foreach (var finding in findings)
            UpsertStatus(pending, finding, status, user, reason, time);

        save(pending);
        store.Entries = pending.Entries;
    }
}
