namespace AcmvDoc.Core.ClashCheck;

/// <summary>Median-split bounding volume tree. Long boxes span cells without being duplicated.</summary>
public sealed class ClashBoxIndex
{
    private sealed record Node(BoundingBoxMm Bounds, int Index, Node? Left = null, Node? Right = null)
    {
        public bool Exhausted;
    }

    private readonly Node? _root;

    public ClashBoxIndex(IReadOnlyList<BoundingBoxMm?> boxes)
    {
        var ids = Enumerable.Range(0, boxes.Count).Where(i => boxes[i] != null).ToArray();
        _root = ids.Length == 0 ? null : Build(0, ids.Length);

        Node Build(int start, int count)
        {
            var bounds = boxes[ids[start]]!;
            if (count == 1) return new(bounds, ids[start]);
            for (int i = start + 1; i < start + count; i++)
                bounds = bounds.Union(boxes[ids[i]]!);

            double Center(BoundingBoxMm b) => bounds.SizeZ > Math.Max(bounds.SizeX, bounds.SizeY)
                ? b.CenterZ : bounds.SizeX >= bounds.SizeY ? b.CenterX : b.CenterY;
            Array.Sort(ids, start, count, Comparer<int>.Create((a, b) => Center(boxes[a]!).CompareTo(Center(boxes[b]!))));
            int half = count / 2;
            return new(bounds, -1, Build(start, half), Build(start + half, count - half));
        }
    }

    // Grouping permanently retires visited leaves. Preserve the original breadth-first tie order.
    public List<int> Query(BoundingBoxMm box, bool[]? visited = null)
    {
        var hits = new List<int>();
        Search(_root);
        hits.Sort();
        return hits;

        void Search(Node? node)
        {
            if (node is null || node.Exhausted || !box.Intersects(node.Bounds)) return;
            if (node.Index >= 0)
            {
                if (visited?[node.Index] == true) node.Exhausted = true;
                else hits.Add(node.Index);
                return;
            }
            Search(node.Left);
            Search(node.Right);
            node.Exhausted = node.Left!.Exhausted && node.Right!.Exhausted;
        }
    }
}
