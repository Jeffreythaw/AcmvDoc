using System.Globalization;

namespace AcmvDoc.Core.ClashCheck;

/// <summary>
/// Resolves nearest grid intersection labels and groups nearby clashes that share the same
/// level, discipline/category pair, and cause.
/// </summary>
public static class ClashGroupingEngine
{
    public static string FindNearestGridLabel(
        BoundingBoxMm pointBox,
        IReadOnlyList<GridLineSnapshot> hostGrids)
    {
        if (hostGrids.Count == 0)
            return "-";

        var cx = pointBox.CenterX;
        var cy = pointBox.CenterY;

        GridLineSnapshot? bestXGrid = null;
        double bestXDist = double.MaxValue;
        GridLineSnapshot? bestYGrid = null;
        double bestYDist = double.MaxValue;

        foreach (var g in hostGrids)
        {
            var dx = g.EndXMm - g.StartXMm;
            var dy = g.EndYMm - g.StartYMm;
            var len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-6)
                continue;

            var perpDist = Math.Abs((cx - g.StartXMm) * dy - (cy - g.StartYMm) * dx) / len;
            var isVertical = Math.Abs(dy) >= Math.Abs(dx);

            if (isVertical)
            {
                if (perpDist < bestXDist)
                {
                    bestXDist = perpDist;
                    bestXGrid = g;
                }
            }
            else
            {
                if (perpDist < bestYDist)
                {
                    bestYDist = perpDist;
                    bestYGrid = g;
                }
            }
        }

        if (bestXGrid is not null && bestYGrid is not null)
            return $"{bestXGrid.Name} / {bestYGrid.Name}";

        if (bestXGrid is not null)
            return bestXGrid.Name;

        if (bestYGrid is not null)
            return bestYGrid.Name;

        return "-";
    }

    public static (IReadOnlyList<ClashFinding> TaggedFindings, IReadOnlyList<ClashGroup> Groups) GroupFindings(
        IReadOnlyList<ClashFinding> findings,
        double clusterDistanceMm)
    {
        if (findings.Count == 0)
            return (Array.Empty<ClashFinding>(), Array.Empty<ClashGroup>());

        var maxDist = Math.Max(0, clusterDistanceMm);
        var sorted = findings
            .OrderBy(f => f.ResultKind)
            .ThenBy(f => f.LevelName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.ElementA.CategoryDisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.ElementB.CategoryDisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.ClashKey, StringComparer.Ordinal)
            .ToList();

        var index = new ClashBoxIndex(sorted.Select(f => f.ClashBoxMm).ToArray());
        var visited = new bool[sorted.Count];
        var rawClusters = new List<List<ClashFinding>>();

        for (var i = 0; i < sorted.Count; i++)
        {
            if (visited[i])
                continue;

            visited[i] = true;
            var cluster = new List<ClashFinding> { sorted[i] };
            var queue = new Queue<int>();
            queue.Enqueue(i);

            while (queue.Count > 0)
            {
                var currIdx = queue.Dequeue();
                var curr = sorted[currIdx];

                foreach (var j in index.Query(curr.ClashBoxMm.Expand(maxDist), visited))
                {
                    var candidate = sorted[j];
                    if (SharesCause(curr, candidate) && IsNearby(curr, candidate, maxDist))
                    {
                        visited[j] = true;
                        cluster.Add(candidate);
                        queue.Enqueue(j);
                    }
                }
            }

            rawClusters.Add(cluster);
        }

        var groups = new List<ClashGroup>(rawClusters.Count);
        var taggedFindings = new List<ClashFinding>(sorted.Count);

        for (var idx = 0; idx < rawClusters.Count; idx++)
        {
            var groupId = string.Create(CultureInfo.InvariantCulture, $"GRP-{idx + 1:000}");
            var members = rawClusters[idx]
                .Select(f => f with { GroupId = groupId })
                .ToList();

            var first = members[0];
            var worst = members.Min(m => m.ResultKind);
            var cause = BuildCauseSummary(first, members.Count);

            groups.Add(new ClashGroup(
                GroupId: groupId,
                LevelName: first.LevelName,
                GridLocation: first.GridLocation,
                CauseSummary: cause,
                WorstResultKind: worst,
                Findings: members));

            taggedFindings.AddRange(members);
        }

        return (taggedFindings, groups);
    }

    private static bool SharesCause(ClashFinding a, ClashFinding b)
    {
        if (!string.Equals(a.LevelName, b.LevelName, StringComparison.OrdinalIgnoreCase))
            return false;

        if (!string.Equals(a.ElementA.CategoryDisplayName, b.ElementA.CategoryDisplayName, StringComparison.OrdinalIgnoreCase))
            return false;

        if (!string.Equals(a.ElementB.CategoryDisplayName, b.ElementB.CategoryDisplayName, StringComparison.OrdinalIgnoreCase))
            return false;

        if (!string.Equals(a.ElementB.ModelDisplayName, b.ElementB.ModelDisplayName, StringComparison.OrdinalIgnoreCase))
            return false;

        // Same system or same shared element strengthens same-cause clustering
        if (!string.IsNullOrWhiteSpace(a.ElementA.SystemName)
            && !string.IsNullOrWhiteSpace(b.ElementA.SystemName)
            && !string.Equals(a.ElementA.SystemName, b.ElementA.SystemName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    private static bool IsNearby(ClashFinding a, ClashFinding b, double maxDistanceMm)
    {
        if (a.ClashBoxMm.DistanceTo(b.ClashBoxMm) <= maxDistanceMm)
            return true;

        return a.ClashBoxMm.CenterDistanceTo(b.ClashBoxMm) <= maxDistanceMm;
    }

    private static string BuildCauseSummary(ClashFinding rep, int count)
    {
        var sys = string.IsNullOrWhiteSpace(rep.ElementA.SystemName)
            ? rep.ElementA.CategoryDisplayName
            : $"{rep.ElementA.CategoryDisplayName} ({rep.ElementA.SystemName})";

        return $"{sys} vs {rep.ElementB.CategoryDisplayName} [{rep.ElementB.ModelDisplayName}] ({count} item{(count == 1 ? string.Empty : "s")})";
    }
}
