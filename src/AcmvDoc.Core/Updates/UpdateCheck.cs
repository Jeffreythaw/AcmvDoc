using System.Text.Json;

namespace AcmvDoc.Core.Updates;

/// <summary>What the last check found, kept in %AppData%\AcmvDoc\update-state.json.</summary>
public sealed record UpdateState(DateTimeOffset CheckedAtUtc, string? LatestTag, string? NotifiedTag)
{
    public static UpdateState Empty { get; } = new(DateTimeOffset.MinValue, null, null);
}

/// <summary>
/// Asks GitHub for the latest published release. Only a plain web request is made: no model,
/// project, user or computer data is sent, and nothing is downloaded or installed.
/// </summary>
public static class UpdateCheck
{
    public const string DownloadPageUrl = "https://github.com/Jeffreythaw/AcmvDoc/releases/latest";
    public const string StateFileName = "update-state.json";

    private const string LatestReleaseApiUrl = "https://api.github.com/repos/Jeffreythaw/AcmvDoc/releases/latest";
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(24);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    public static Version CurrentVersion { get; } =
        typeof(UpdateCheck).Assembly.GetName().Version ?? new Version(0, 0, 0);

    /// <summary>Reads "v0.4.0" or "0.4.0"; anything else gives null.</summary>
    public static Version? ParseTag(string? tag)
    {
        var text = (tag ?? string.Empty).Trim().TrimStart('v', 'V');
        return Version.TryParse(text, out var version) && version.Build >= 0 ? version : null;
    }

    public static bool IsNewer(string? tag, Version current)
    {
        ArgumentNullException.ThrowIfNull(current);
        return ParseTag(tag) is { } latest
            && new Version(latest.Major, latest.Minor, latest.Build)
                > new Version(current.Major, current.Minor, Math.Max(0, current.Build));
    }

    public static bool IsDue(UpdateState state, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(state);
        // A time in the future means the clock was changed; check again instead of waiting for it.
        return state.CheckedAtUtc > nowUtc || nowUtc - state.CheckedAtUtc >= CheckInterval;
    }

    public static string? ReadTag(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty("tag_name", out var tag)
            && tag.ValueKind == JsonValueKind.String
                ? tag.GetString()
                : null;
    }

    public static async Task<string> FetchLatestTagAsync()
    {
        using var client = new HttpClient { Timeout = RequestTimeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("AcmvDoc");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

        var json = await client.GetStringAsync(LatestReleaseApiUrl).ConfigureAwait(false);
        var tag = ReadTag(json);
        return ParseTag(tag) is not null
            ? tag!
            : throw new InvalidOperationException("The release information could not be read.");
    }

    public static UpdateState LoadState(string path)
    {
        try
        {
            return File.Exists(path)
                ? JsonSerializer.Deserialize<UpdateState>(File.ReadAllText(path)) ?? UpdateState.Empty
                : UpdateState.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Only a cache: an unreadable file just means the next check runs now.
            return UpdateState.Empty;
        }
    }

    public static void SaveState(string path, UpdateState state)
    {
        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(state));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only a cache: failing to save it must never disturb Revit.
        }
    }
}
