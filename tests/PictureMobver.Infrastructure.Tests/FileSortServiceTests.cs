using PictureMobver.Core;
using PictureMobver.Core.Abstractions;
using PictureMobver.Infrastructure.Files;

namespace PictureMobver.Infrastructure.Tests;

public sealed class FileSortServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"pm-{Guid.NewGuid():N}");
    private readonly IFileSortService _service = new FileSortService();

    [Fact]
    public void MoveMovesFile()
    {
        var source = MakeFile("source", "a.png", "content");
        var result = _service.Sort(source, Path.Combine(_root, "target"), SortMode.Move);
        Assert.False(File.Exists(source));
        Assert.Equal("content", File.ReadAllText(result.DestinationPath));
    }

    [Fact]
    public void CopyKeepsOriginal()
    {
        var source = MakeFile("source", "a.jpg", "content");
        var result = _service.Sort(source, Path.Combine(_root, "target"), SortMode.Copy);
        Assert.True(File.Exists(source));
        Assert.Equal("content", File.ReadAllText(result.DestinationPath));
    }

    [Fact]
    public void ExistingNameIsNotOverwritten()
    {
        var source = MakeFile("source", "a.webp", "new");
        var target = Path.Combine(_root, "target");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "a.webp"), "old");
        var result = _service.Sort(source, target, SortMode.Copy);
        Assert.Equal("a (1).webp", Path.GetFileName(result.DestinationPath));
        Assert.Equal("old", File.ReadAllText(Path.Combine(target, "a.webp")));
    }

    [Fact]
    public void UndoMoveRestoresOriginal()
    {
        var source = MakeFile("source", "a.gif", "gif");
        var result = _service.Sort(source, Path.Combine(_root, "target"), SortMode.Move);
        _service.Undo(result);
        Assert.Equal("gif", File.ReadAllText(source));
        Assert.False(File.Exists(result.DestinationPath));
    }

    [Fact]
    public void UndoCopyRemovesOnlyCopy()
    {
        var source = MakeFile("source", "a.png", "png");
        var result = _service.Sort(source, Path.Combine(_root, "target"), SortMode.Copy);
        _service.Undo(result);
        Assert.True(File.Exists(source));
        Assert.False(File.Exists(result.DestinationPath));
    }

    private string MakeFile(string folder, string name, string contents)
    {
        var directory = Path.Combine(_root, folder);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name);
        File.WriteAllText(path, contents);
        return path;
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }
}
