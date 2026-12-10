using PictureMobver.Application.Tags;
using PictureMobver.Core;
using PictureMobver.Core.Media;
using PictureMobver.Core.Tags;
using System.Collections.ObjectModel;

namespace PictureMobver.App.Features.LocalLibrary;

/// <summary>
/// Coordinates the local tag editor and the independent include/exclude filter controls.
/// </summary>
internal sealed class LocalLibraryTagController : IDisposable
{
    private readonly LocalLibraryTagEditorController _editor;
    private readonly LocalLibraryTagFilterController _filters;

    public LocalLibraryTagController(
        LocalLibraryView view,
        IMediaLibraryRepository mediaLibraryRepository,
        IMediaAssetRegistrar mediaAssetRegistrar,
        ITagRepository tagRepository,
        AssignTagsUseCase assignTags,
        RemoveTagsUseCase removeTags,
        SearchTagsUseCase searchTags,
        GetOrCreateTagUseCase getOrCreateTag,
        ObservableCollection<ImageFileRecord> allImages,
        ObservableCollection<ImageFileRecord> visibleImages,
        Func<Task> applySearchFilter,
        Func<bool> shouldRefreshSearch)
    {
        _editor = new LocalLibraryTagEditorController(
            view, mediaLibraryRepository, mediaAssetRegistrar, tagRepository,
            assignTags, removeTags, searchTags, allImages, visibleImages,
            applySearchFilter, shouldRefreshSearch);
        _filters = new LocalLibraryTagFilterController(
            view, searchTags, getOrCreateTag, applySearchFilter);
    }

    public IReadOnlyList<string> IncludedFilters => _filters.IncludedFilters;
    public IReadOnlyList<string> ExcludedFilters => _filters.ExcludedFilters;
    public bool HasFilters => _filters.HasFilters;

    public void Attach()
    {
        _editor.Attach();
        _filters.Attach();
    }

    public Task LoadForImageAsync(ImageFileRecord item) => _editor.LoadForImageAsync(item);

    public void ClearSelection() => _editor.ClearSelection();

    public void Dispose()
    {
        _editor.Dispose();
        _filters.Dispose();
    }
}
