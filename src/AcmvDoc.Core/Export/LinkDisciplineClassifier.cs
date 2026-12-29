using AcmvDoc.Core.Models;

namespace AcmvDoc.Core.Export;

public enum LinkDiscipline
{
    Unknown,
    Architectural,
    Structural,
    MepCoordination
}

/// <summary>
/// Classifies RevitLinkInstance names/paths into Architectural, Structural, or Other MEP Coordination
/// using keyword lists from acmv-doc-config.json.
/// </summary>
public static class LinkDisciplineClassifier
{
    public static LinkDiscipline Classify(string? linkNameOrPath, LinkOverrideConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (string.IsNullOrWhiteSpace(linkNameOrPath))
            return LinkDiscipline.Unknown;

        var normalized = linkNameOrPath.ToUpperInvariant();

        if (ContainsAnyKeyword(normalized, config.Structural.Keywords))
            return LinkDiscipline.Structural;

        if (ContainsAnyKeyword(normalized, config.Architectural.Keywords))
            return LinkDiscipline.Architectural;

        if (ContainsAnyKeyword(normalized, config.MepCoordination.Keywords))
            return LinkDiscipline.MepCoordination;

        return LinkDiscipline.Unknown;
    }

    public static LinkStyleRule? ResolveStyleRule(string? linkNameOrPath, LinkOverrideConfig config)
    {
        return Classify(linkNameOrPath, config) switch
        {
            LinkDiscipline.Architectural => config.Architectural,
            LinkDiscipline.Structural => config.Structural,
            LinkDiscipline.MepCoordination => config.MepCoordination,
            _ => null
        };
    }

    private static bool ContainsAnyKeyword(string haystackUpper, IEnumerable<string> keywords)
    {
        foreach (var keyword in keywords)
        {
            if (string.IsNullOrWhiteSpace(keyword))
                continue;

            if (haystackUpper.Contains(keyword.Trim().ToUpperInvariant(), StringComparison.Ordinal))
                return true;
        }

        return false;
    }
}
