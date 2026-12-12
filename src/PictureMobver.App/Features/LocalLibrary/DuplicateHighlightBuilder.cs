using PictureMobver.App.Features.Gallery;
using PictureMobver.Core.Duplicates;

namespace PictureMobver.App.Features.LocalLibrary;

/// <summary>
/// Converts the last completed duplicate scan into path-based labels for the library.
/// This projection is independent from Avalonia and can be tested as a pure function.
/// </summary>
internal static class DuplicateHighlightBuilder
{
    public static IReadOnlyDictionary<string, string> Build(DuplicateScanResult? result)
    {
        var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (result is null)
            return labels;

        foreach (var file in result.Files)
            labels[NormalizePath(file.FullPath)] = "UNIQUE · scanned, no duplicate match";

        // Visual groups replace the initial UNIQUE label, while exact groups have highest priority.
        AddGroupLabels(result.VisualGroups, "VISUAL MATCH", labels, overwrite: true);
        AddGroupLabels(result.ExactGroups, "EXACT DUPLICATE", labels, overwrite: true);

        return labels;
    }

    private static void AddGroupLabels(
        IReadOnlyList<DuplicateGroup> groups,
        string labelPrefix,
        IDictionary<string, string> labels,
        bool overwrite)
    {
        for (var index = 0; index < groups.Count; index++)
        {
            var group = groups[index];
            var label =
                $"{labelPrefix} · group {index + 1} · {group.Files.Count} files · recoverable {DisplayFormat.Bytes(group.WastedBytes)}";

            foreach (var file in group.Files)
            {
                var path = NormalizePath(file.FullPath);
                if (overwrite)
                    labels[path] = label;
                else
                    labels.TryAdd(path, label);
            }
        }
    }

    private static string NormalizePath(string path) => Path.GetFullPath(path);
}
