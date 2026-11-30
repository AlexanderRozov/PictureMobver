using PictureMobver.Core.Duplicates;
using System.Numerics;

namespace PictureMobver.Infrastructure.Duplicates;

/// <summary>
/// Deterministic perceptual matcher. A BK-tree narrows candidate representatives by
/// pHash Hamming distance; dHash is then used as a second independent filter.
/// Group members are compared with the representative to avoid transitive A~B~C chains.
/// </summary>
public sealed class DuplicateMatcher
{
    public IReadOnlyList<DuplicateGroup> FindExactGroups(IReadOnlyCollection<DuplicateFileRecord> files) =>
        files.GroupBy(file => file.Sha256, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => new DuplicateGroup(DuplicateGroupKind.Exact,
                group.OrderBy(file => file.FullPath, StringComparer.OrdinalIgnoreCase).ToArray()))
            .OrderByDescending(group => group.Files.Count)
            .ToArray();

    public IReadOnlyList<DuplicateGroup> FindVisualGroups(
        IReadOnlyCollection<DuplicateFileRecord> files, int pHashThreshold, int dHashThreshold)
    {
        if (pHashThreshold is < 0 or > 64) throw new ArgumentOutOfRangeException(nameof(pHashThreshold));
        if (dHashThreshold is < 0 or > 64) throw new ArgumentOutOfRangeException(nameof(dHashThreshold));

        var exactPaths = FindExactGroups(files).SelectMany(group => group.Files)
            .Select(file => file.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidates = files
            .Where(file => !exactPaths.Contains(file.FullPath) &&
                           !file.IsAnimated && file.PHash.HasValue && file.DHash.HasValue)
            .OrderBy(file => file.FullPath, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var groups = new List<List<DuplicateFileRecord>>();
        var representatives = new BkTree();
        foreach (var candidate in candidates)
        {
            List<DuplicateFileRecord>? bestGroup = null;
            var bestScore = int.MaxValue;

            foreach (var group in representatives.Find(candidate.PHash!.Value, pHashThreshold))
            {
                var representative = group[0];
                var pDistance = HammingDistance(candidate.PHash.Value, representative.PHash!.Value);
                var dDistance = HammingDistance(candidate.DHash!.Value, representative.DHash!.Value);
                if (dDistance > dHashThreshold) continue;

                var score = pDistance + dDistance;
                if (score >= bestScore) continue;
                bestScore = score;
                bestGroup = group;
            }

            if (bestGroup is null)
            {
                var newGroup = new List<DuplicateFileRecord> { candidate };
                groups.Add(newGroup);
                representatives.Add(newGroup);
            }
            else
            {
                bestGroup.Add(candidate);
            }
        }

        return groups.Where(group => group.Count > 1)
            .Select(group =>
            {
                var representative = group[0];
                var pDistances = group.Select(file => HammingDistance(file.PHash!.Value, representative.PHash!.Value));
                var dDistances = group.Select(file => HammingDistance(file.DHash!.Value, representative.DHash!.Value));
                return new DuplicateGroup(DuplicateGroupKind.Visual, group.ToArray(),
                    pDistances.Max(), dDistances.Max());
            })
            .OrderByDescending(group => group.Files.Count)
            .ToArray();
    }

    public static int HammingDistance(ulong left, ulong right) => BitOperations.PopCount(left ^ right);

    private sealed class BkTree
    {
        private Node? _root;

        public void Add(List<DuplicateFileRecord> group)
        {
            var hash = group[0].PHash!.Value;
            if (_root is null)
            {
                _root = new Node(hash, group);
                return;
            }

            var current = _root;
            while (true)
            {
                var distance = HammingDistance(hash, current.Hash);
                if (distance == 0)
                {
                    current.Groups.Add(group);
                    return;
                }

                if (!current.Children.TryGetValue(distance, out var child))
                {
                    current.Children.Add(distance, new Node(hash, group));
                    return;
                }
                current = child;
            }
        }

        public IEnumerable<List<DuplicateFileRecord>> Find(ulong hash, int maximumDistance)
        {
            if (_root is null) yield break;
            var pending = new Stack<Node>();
            pending.Push(_root);
            while (pending.Count > 0)
            {
                var node = pending.Pop();
                var distance = HammingDistance(hash, node.Hash);
                if (distance <= maximumDistance)
                    foreach (var group in node.Groups) yield return group;

                var minimum = distance - maximumDistance;
                var maximum = distance + maximumDistance;
                foreach (var child in node.Children)
                    if (child.Key >= minimum && child.Key <= maximum)
                        pending.Push(child.Value);
            }
        }

        private sealed class Node(ulong hash, List<DuplicateFileRecord> group)
        {
            public ulong Hash { get; } = hash;
            public List<List<DuplicateFileRecord>> Groups { get; } = [group];
            public Dictionary<int, Node> Children { get; } = [];
        }
    }
}
