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
        if (string.IsNullOrWhiteSpace(json))
            return new ClashStatusStore();

        try
        {
            var store = JsonSerializer.Deserialize<ClashStatusStore>(json, JsonOptions);
            if (store is null)
                return new ClashStatusStore();

            store.Entries ??= new Dictionary<string, ClashStatusRecord>(StringComparer.Ordinal);
            return store;
        }
        catch (JsonException)
        {
            return new ClashStatusStore();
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
}
