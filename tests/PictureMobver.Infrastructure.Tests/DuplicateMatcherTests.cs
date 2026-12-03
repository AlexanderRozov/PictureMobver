using PictureMobver.Core.Duplicates;
using PictureMobver.Infrastructure.Duplicates;

namespace PictureMobver.Infrastructure.Tests;

public sealed class DuplicateMatcherTests
{
    private readonly DuplicateMatcher _matcher = new();

    [Fact]
    public void FindExactGroups_GroupsOnlyEqualSha256()
    {
        var files = new[]
        {
            Create("a.png", "AA", 0, 0),
            Create("b.jpg", "AA", 0, 0),
            Create("c.png", "BB", 0, 0)
        };

        var groups = _matcher.FindExactGroups(files);

        var group = Assert.Single(groups);
        Assert.Equal(DuplicateGroupKind.Exact, group.Kind);
        Assert.Equal(2, group.Files.Count);
    }

    [Fact]
    public void FindVisualGroups_DoesNotMergeAnimatedFiles()
    {
        var files = new[]
        {
            Create("a.gif", "AA", 0, 0, animated: true),
            Create("b.gif", "BB", 0, 0, animated: true)
        };

        Assert.Empty(_matcher.FindVisualGroups(files, 8, 10));
    }

    [Fact]
    public void FindVisualGroups_UsesBothPerceptualDistances()
    {
        var files = new[]
        {
            Create("a.png", "AA", 0, 0),
            Create("b.png", "BB", 0b11, 0b1),
            Create("c.png", "CC", 0b1111111111, 0)
        };

        var groups = _matcher.FindVisualGroups(files, 2, 2);

        var group = Assert.Single(groups);
        Assert.Equal(2, group.Files.Count);
    }


    [Fact]
    public void FindVisualGroups_DoesNotMergeTransitiveSimilarityChain()
    {
        var files = new[]
        {
            Create("a.png", "AA", 0b000, 0),
            Create("b.png", "BB", 0b001, 0),
            Create("c.png", "CC", 0b011, 0)
        };

        var groups = _matcher.FindVisualGroups(files, pHashThreshold: 1, dHashThreshold: 0);

        var group = Assert.Single(groups);
        Assert.Equal(2, group.Files.Count);
        Assert.DoesNotContain(group.Files, file => file.FullPath == "c.png");
    }

    [Fact]
    public void HammingDistance_CountsDifferentBits()
    {
        Assert.Equal(4, DuplicateMatcher.HammingDistance(0b1011, 0b0100));
    }

    private static DuplicateFileRecord Create(
        string name, string sha, ulong pHash, ulong dHash, bool animated = false) =>
        new(name, 100, DateTime.UnixEpoch, sha, pHash, dHash, animated, 10, 10, "PNG");
}
