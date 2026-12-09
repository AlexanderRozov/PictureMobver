using PictureMobver.App.Features.LocalLibrary;
using PictureMobver.Core.Duplicates;
using Xunit;

namespace PictureMobver.App.Tests;

public sealed class DuplicateHighlightBuilderTests
{
    [Fact]
    public void Build_NullResult_ReturnsNoLabels()
    {
        Assert.Empty(DuplicateHighlightBuilder.Build(null));
    }

    [Fact]
    public void Build_LabelsScannedFilesAsUnique()
    {
        var result = CreateResult(files: [CreateFile("unique.png", 100)]);

        var labels = DuplicateHighlightBuilder.Build(result);

        Assert.Equal(
            "UNIQUE · scanned, no duplicate match",
            labels[Normalize("unique.png")]);
    }

    [Fact]
    public void Build_ExactGroupsOverrideUniqueLabels_AndUseRecoverableBytes()
    {
        var result = CreateResult(
            files: [CreateFile("first.png", 900), CreateFile("second.png", 400)],
            exactGroups:
            [
                CreateGroup(DuplicateGroupKind.Exact,
                    CreateFile("first.png", 900),
                    CreateFile("second.png", 400))
            ]);

        var labels = DuplicateHighlightBuilder.Build(result);

        Assert.Contains("EXACT DUPLICATE · group 1 · 2 files", labels[Normalize("first.png")]);
        Assert.Contains("recoverable 400.0 B", labels[Normalize("first.png")]);
        Assert.Equal(labels[Normalize("first.png")], labels[Normalize("second.png")]);
    }

    [Fact]
    public void Build_VisualGroupsDoNotReplaceExactMatches()
    {
        var result = CreateResult(
            files: [CreateFile("same.png", 500), CreateFile("visual.png", 300)],
            exactGroups:
            [
                CreateGroup(DuplicateGroupKind.Exact, CreateFile("same.png", 500))
            ],
            visualGroups:
            [
                CreateGroup(DuplicateGroupKind.Visual,
                    CreateFile("same.png", 500),
                    CreateFile("visual.png", 300))
            ]);

        var labels = DuplicateHighlightBuilder.Build(result);

        Assert.StartsWith("EXACT DUPLICATE", labels[Normalize("same.png")]);
        Assert.StartsWith("VISUAL MATCH", labels[Normalize("visual.png")]);
    }

    [Fact]
    public void Build_UsesCaseInsensitiveNormalizedPaths()
    {
        var result = CreateResult(
            files: [CreateFile("Folder\\Image.png", 100)]);

        var labels = DuplicateHighlightBuilder.Build(result);

        Assert.True(labels.ContainsKey(Normalize("folder\\image.PNG")));
    }

    private static DuplicateScanResult CreateResult(
        IReadOnlyList<DuplicateFileRecord>? files = null,
        IReadOnlyList<DuplicateGroup>? exactGroups = null,
        IReadOnlyList<DuplicateGroup>? visualGroups = null) =>
        new(
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch,
            files ?? [],
            exactGroups ?? [],
            visualGroups ?? [],
            []);

    private static DuplicateGroup CreateGroup(
        DuplicateGroupKind kind,
        params DuplicateFileRecord[] files) =>
        new(kind, files);

    private static DuplicateFileRecord CreateFile(string path, long size) =>
        new(path, size, DateTime.UnixEpoch, "sha256", null, null, false, 1, 1, "png");

    private static string Normalize(string path) => Path.GetFullPath(path);
}
