using System.Numerics;
using PictureMobver.Core.Duplicates;

namespace PictureMobver.Infrastructure.Duplicates;

/// <summary>Deterministic MVP matcher. Members are compared with a group's representative,
/// avoiding transitive A~B~C chains from merging visually dissimilar endpoints.</summary>
public sealed class DuplicateMatcher
{
    public IReadOnlyList<DuplicateGroup> FindExactGroups(
        IReadOnlyCollection<DuplicateFileRecord> files) =>
        files.GroupBy(file => file.Sha256, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => new DuplicateGroup(
                DuplicateGroupKind.Exact,
                group.OrderBy(file => file.FullPath, StringComparer.OrdinalIgnoreCase).ToArray()))
            .OrderByDescending(group => group.Files.Count)
            .ToArray();

    public IReadOnlyList<DuplicateGroup> FindVisualGroups(
        IReadOnlyCollection<DuplicateFileRecord> files,
        int pHashThreshold,
        int dHashThreshold)
    {
        if (pHashThreshold is < 0 or > 64) throw new ArgumentOutOfRangeException(nameof(pHashThreshold));
        if (dHashThreshold is < 0 or > 64) throw new ArgumentOutOfRangeException(nameof(dHashThreshold));

        var exactPaths = FindExactGroups(files)
            .SelectMany(group => group.Files)
            .Select(file => file.FullPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var candidates = files
            .Where(file => !exactPaths.Contains(file.FullPath) &&
                           !file.IsAnimated && file.PHash.HasValue && file.DHash.HasValue)
            .OrderBy(file => file.FullPath, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var groups = new List<List<DuplicateFileRecord>>();
        foreach (var candidate in candidates)
        {
            List<DuplicateFileRecord>? bestGroup = null;
            var bestScore = int.MaxValue;

            foreach (var group in groups)
            {
                var representative = group[0];
                var pDistance = HammingDistance(candidate.PHash!.Value, representative.PHash!.Value);
                var dDistance = HammingDistance(candidate.DHash!.Value, representative.DHash!.Value);
                if (pDistance > pHashThreshold || dDistance > dHashThreshold) continue;

                var score = pDistance + dDistance;
                if (score < bestScore)
                {
                    bestScore = score;
                    bestGroup = group;
                }
            }

            if (bestGroup is null)
                groups.Add([candidate]);
            else
                bestGroup.Add(candidate);
        }

        return groups
            .Where(group => group.Count > 1)
            .Select(group =>
            {
                var representative = group[0];
                var pDistances = group.Select(file => HammingDistance(file.PHash!.Value, representative.PHash!.Value));
                var dDistances = group.Select(file => HammingDistance(file.DHash!.Value, representative.DHash!.Value));
                return new DuplicateGroup(
                    DuplicateGroupKind.Visual,
                    group.ToArray(),
                    pDistances.Max(),
                    dDistances.Max());
            })
            .OrderByDescending(group => group.Files.Count)
            .ToArray();
    }

    public static int HammingDistance(ulong left, ulong right) =>
        BitOperations.PopCount(left ^ right);
}
