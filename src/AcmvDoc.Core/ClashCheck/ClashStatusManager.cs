using System.Text.Json;

namespace AcmvDoc.Core.ClashCheck;

/// <summary>
/// Manages persistent clash review status (New / Reviewed / Accepted),
/// enforces mandatory reasons for Accepted clashes, serializes to/from project-local JSON,
/// and automatically resets status to New when either element moves or changes size.
/// </summary>
public static class ClashStatusManager
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static string Serialize(ClashStatusStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        return JsonSerializer.Serialize(store, JsonOptions);
    }

    public static ClashStatusStore Deserialize(string? json)
    {
        const string message = "Saved clash history is damaged or unsupported. Nothing was overwritten. Restore a valid project backup.";
        try
        {
            var store = JsonSerializer.Deserialize<ClashStatusStore>(json ?? "", JsonOptions);
            if (store?.SchemaVersion != "1.0" || store.Entries is null ||
                store.Entries.Any(pair => pair.Value is not { Geometry.First.BoundsMm: not null, Geometry.Second.BoundsMm: not null } record
                    || string.IsNullOrWhiteSpace(pair.Key) || record.UpdatedBy is null || record.Reason is null
                    || string.IsNullOrWhiteSpace(record.Geometry.First.UniqueId) || string.IsNullOrWhiteSpace(record.Geometry.Second.UniqueId)
                    || pair.Key != record.ClashKey || !Enum.IsDefined(record.Status)
                    || !ValidateStatusUpdate(record.Status, record.Reason, record.UpdatedBy).Success))
                throw new InvalidDataException(message);
            return store;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(message, ex);
        }
    }

    public static (bool Success, string? ErrorMessage) ValidateStatusUpdate(
        ClashReviewStatus newStatus,
        string? reason,
        string? updatedBy)
    {
        if (newStatus == ClashReviewStatus.Accepted && string.IsNullOrWhiteSpace(reason))
            return (false, "A reason is required when marking a clash as Accepted.");

        if (newStatus != ClashReviewStatus.New && string.IsNullOrWhiteSpace(updatedBy))
            return (false, "Reviewer user name is required.");

        return (true, null);
    }

    public static ClashStatusRecord UpsertStatus(
        ClashStatusStore store,
        ClashFinding finding,
        ClashReviewStatus newStatus,
        string updatedBy,
        string? reason,
        DateTimeOffset timestampUtc)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(finding);

        var (ok, err) = ValidateStatusUpdate(newStatus, reason, updatedBy);
        if (!ok)
            throw new ArgumentException(err, nameof(reason));

        var record = new ClashStatusRecord(
            ClashKey: finding.ClashKey,
            Status: newStatus,
            UpdatedBy: (updatedBy ?? string.Empty).Trim(),
            UpdatedAtUtc: timestampUtc,
            Reason: (reason ?? string.Empty).Trim(),
            Geometry: finding.GeometrySnapshot);

        store.Entries[finding.ClashKey] = record;
        return record;
    }

    public static (ClashReviewStatus Status, bool WasReset, string UpdatedBy, DateTimeOffset? UpdatedAtUtc, string Reason) ResolveForFinding(
        ClashStatusStore? store,
        string clashKey,
        ClashGeometrySnapshot currentGeometry,
        double moveToleranceMm = 2.0)
    {
        if (store is null || !store.Entries.TryGetValue(clashKey, out var stored))
            return (ClashReviewStatus.New, false, string.Empty, null, string.Empty);

        if (stored.Status != ClashReviewStatus.New
            && ClashKeyGenerator.HasGeometryChanged(stored.Geometry, currentGeometry, moveToleranceMm))
        {
            return (
                ClashReviewStatus.New,
                true,
                stored.UpdatedBy,
                stored.UpdatedAtUtc,
                $"Auto-reset to New (previous {stored.Status} by {stored.UpdatedBy} invalidated by element move/resize).");
        }

        return (stored.Status, false, stored.UpdatedBy, stored.UpdatedAtUtc, stored.Reason);
    }

    public static void SaveStatuses(ClashStatusStore store, IEnumerable<ClashFinding> findings,
        ClashReviewStatus status, string user, string reason, DateTimeOffset time,
        Action<ClashStatusStore> save)
    {
        var pending = new ClashStatusStore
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
