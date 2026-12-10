namespace PictureMobver.Application.Gallery;

/// <summary>
/// Owns the selected provider set and page-navigation state for the gallery browser.
/// It contains no provider instances or UI controls; the presenter resolves IDs through
/// the provider registry and renders the resulting selection.
/// </summary>
public sealed class GalleryBrowserNavigationState
{
    private readonly HashSet<string> _selectedSourceIds =
        new(StringComparer.OrdinalIgnoreCase) { "danbooru" };

    public int CurrentPage { get; private set; } = 1;
    public bool HasMore { get; private set; }

    public IReadOnlyCollection<string> SelectedSourceIds =>
        _selectedSourceIds.OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToArray();

    public bool IsSourceSelected(string sourceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        return _selectedSourceIds.Contains(sourceId);
    }

    public bool SetSourceSelected(string sourceId, bool selected)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        var changed = selected
            ? _selectedSourceIds.Add(sourceId)
            : _selectedSourceIds.Remove(sourceId);

        if (changed)
            ResetPage();

        return changed;
    }

    public void RestoreSelectedSources(IEnumerable<string> sourceIds)
    {
        ArgumentNullException.ThrowIfNull(sourceIds);
        _selectedSourceIds.Clear();
        foreach (var sourceId in sourceIds)
        {
            if (!string.IsNullOrWhiteSpace(sourceId))
                _selectedSourceIds.Add(sourceId.Trim());
        }

        ResetPage();
    }

    public void SetPage(int page) => CurrentPage = Math.Max(1, page);

    public void ResetPage()
    {
        CurrentPage = 1;
        HasMore = false;
    }

    public int BeginSearch(bool resetPage)
    {
        if (resetPage)
            ResetPage();

        return CurrentPage;
    }

    public void ApplySearchOutcome(int page, bool hasMore)
    {
        SetPage(page);
        HasMore = hasMore;
    }

    public bool TryAdvancePage()
    {
        if (!HasMore || CurrentPage == int.MaxValue)
            return false;

        CurrentPage++;
        HasMore = false;
        return true;
    }
}
