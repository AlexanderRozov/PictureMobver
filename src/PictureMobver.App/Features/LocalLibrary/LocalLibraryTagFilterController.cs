using PictureMobver.App.Resources;
using PictureMobver.Application.LocalLibrary;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using PictureMobver.Application.Tags;
using PictureMobver.Core.Tags;

namespace PictureMobver.App.Features.LocalLibrary;

internal sealed class LocalLibraryTagFilterController : IDisposable
{
    private readonly LocalLibraryView _view;
    private readonly ITagRepository _tagRepository;
    private readonly GetOrCreateTagUseCase _getOrCreateTag;
    private readonly Func<Task> _applySearchFilter;
    private readonly List<string> _includedFilters = [];
    private readonly List<string> _excludedFilters = [];
    private CancellationTokenSource? _includeSuggestionsCancellation;
    private CancellationTokenSource? _excludeSuggestionsCancellation;

    public LocalLibraryTagFilterController(
        LocalLibraryView view,
        ITagRepository tagRepository,
        GetOrCreateTagUseCase getOrCreateTag,
        Func<Task> applySearchFilter)
    {
        _view = view ?? throw new ArgumentNullException(nameof(view));
        _tagRepository = tagRepository ?? throw new ArgumentNullException(nameof(tagRepository));
        _getOrCreateTag = getOrCreateTag ?? throw new ArgumentNullException(nameof(getOrCreateTag));
        _applySearchFilter = applySearchFilter ?? throw new ArgumentNullException(nameof(applySearchFilter));
    }

    public IReadOnlyList<string> IncludedFilters => _includedFilters;
    public IReadOnlyList<string> ExcludedFilters => _excludedFilters;
    public bool HasFilters => _includedFilters.Count > 0 || _excludedFilters.Count > 0;

    public void Attach()
    {
        _view.AddIncludeTagButton.Click += async (_, _) =>
            await AddTagFilterAsync(_view.IncludeTagInput.Text, include: true);
        _view.IncludeTagInput.TextChanged += async (_, _) =>
            await RefreshTagFilterSuggestionsAsync(include: true);
        _view.IncludeTagInput.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await AddTagFilterAsync(_view.IncludeTagInput.Text, include: true);
            }
        };
        _view.IncludeTagSuggestions.PointerReleased += async (_, e) =>
        {
            if (e.GetCurrentPoint(_view.IncludeTagSuggestions).Properties.PointerUpdateKind ==
                    PointerUpdateKind.LeftButtonReleased &&
                _view.IncludeTagSuggestions.SelectedItem is string tag)
                await AddTagFilterAsync(tag, include: true);
        };
        _view.IncludeTagSuggestions.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && _view.IncludeTagSuggestions.SelectedItem is string tag)
            {
                e.Handled = true;
                await AddTagFilterAsync(tag, include: true);
                _view.IncludeTagInput.Focus();
            }
        };

        _view.AddExcludeTagButton.Click += async (_, _) =>
            await AddTagFilterAsync(_view.ExcludeTagInput.Text, include: false);
        _view.ExcludeTagInput.TextChanged += async (_, _) =>
            await RefreshTagFilterSuggestionsAsync(include: false);
        _view.ExcludeTagInput.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await AddTagFilterAsync(_view.ExcludeTagInput.Text, include: false);
            }
        };
        _view.ExcludeTagSuggestions.PointerReleased += async (_, e) =>
        {
            if (e.GetCurrentPoint(_view.ExcludeTagSuggestions).Properties.PointerUpdateKind ==
                    PointerUpdateKind.LeftButtonReleased &&
                _view.ExcludeTagSuggestions.SelectedItem is string tag)
                await AddTagFilterAsync(tag, include: false);
        };
        _view.ExcludeTagSuggestions.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && _view.ExcludeTagSuggestions.SelectedItem is string tag)
            {
                e.Handled = true;
                await AddTagFilterAsync(tag, include: false);
                _view.ExcludeTagInput.Focus();
            }
        };
        _view.AddIncludeTagButton.IsEnabled = true;
        _view.AddExcludeTagButton.IsEnabled = true;
    }

    private async Task AddTagFilterAsync(string? rawTag, bool include)
    {
        var (tagNamespace, name) = LocalLibraryTagName.Parse(rawTag);
        if (name.Length == 0)
            return;

        try
        {
            var tag = await _getOrCreateTag.ExecuteAsync(new TagInput(tagNamespace, name));
            var target = include ? _includedFilters : _excludedFilters;
            var opposite = include ? _excludedFilters : _includedFilters;
            if (!target.Contains(tag.FullName, StringComparer.OrdinalIgnoreCase))
                target.Add(tag.FullName);
            opposite.RemoveAll(value =>
                string.Equals(value, tag.FullName, StringComparison.OrdinalIgnoreCase));

            var input = include ? _view.IncludeTagInput : _view.ExcludeTagInput;
            var suggestions = include ? _view.IncludeTagSuggestions : _view.ExcludeTagSuggestions;
            input.Text = string.Empty;
            suggestions.ItemsSource = null;
            suggestions.IsVisible = false;
            RenderTagFilterChips();
            await _applySearchFilter();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _view.StatusLabel.Text = string.Format(Strings.Status_LocalTagFilterAddFailed, exception.Message);
        }
    }

    private void RemoveTagFilter(string tag, bool include)
    {
        var target = include ? _includedFilters : _excludedFilters;
        target.RemoveAll(value => string.Equals(value, tag, StringComparison.OrdinalIgnoreCase));
        RenderTagFilterChips();
        _ = _applySearchFilter();
    }

    private void RenderTagFilterChips()
    {
        _view.IncludedTagChips.Children.Clear();
        _view.ExcludedTagChips.Children.Clear();
        RenderTagFilterChipList(_includedFilters, include: true);
        RenderTagFilterChipList(_excludedFilters, include: false);
    }

    private void RenderTagFilterChipList(IReadOnlyList<string> tags, bool include)
    {
        var panel = include ? _view.IncludedTagChips : _view.ExcludedTagChips;
        foreach (var tag in tags)
        {
            var chip = new Button
            {
                Content = $"{tag}  ×",
                Padding = new Thickness(6, 2),
                Margin = new Thickness(2),
                MinHeight = 22,
                FontSize = 9,
                Background = new SolidColorBrush(Color.Parse(include ? "#244A38" : "#4A292B")),
                Foreground = new SolidColorBrush(Color.Parse(include ? "#A7E3BC" : "#F0B0B2")),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(5)
            };
            ToolTip.SetTip(chip, include
                ? $"Require tag '{tag}' on every result"
                : $"Exclude every result with tag '{tag}'");
            chip.Click += (_, _) => RemoveTagFilter(tag, include);
            panel.Children.Add(chip);
        }
    }

    private async Task RefreshTagFilterSuggestionsAsync(bool include)
    {
        var input = include ? _view.IncludeTagInput : _view.ExcludeTagInput;
        var list = include ? _view.IncludeTagSuggestions : _view.ExcludeTagSuggestions;
        var selected = include ? _includedFilters : _excludedFilters;
        var previous = include ? _includeSuggestionsCancellation : _excludeSuggestionsCancellation;
        previous?.Cancel();
        previous?.Dispose();

        var prefix = input.Text?.Trim() ?? string.Empty;
        if (prefix.Length < 2)
        {
            list.ItemsSource = null;
            list.IsVisible = false;
            if (include) _includeSuggestionsCancellation = null;
            else _excludeSuggestionsCancellation = null;
            return;
        }

        var cancellation = new CancellationTokenSource();
        if (include) _includeSuggestionsCancellation = cancellation;
        else _excludeSuggestionsCancellation = cancellation;
        var token = cancellation.Token;
        try
        {
            await Task.Delay(220, token);
            var tags = await _tagRepository.SearchAsync(prefix, 30, token);
            if (token.IsCancellationRequested ||
                !string.Equals(input.Text?.Trim(), prefix, StringComparison.Ordinal))
                return;

            var suggestions = tags
                .Select(tag => tag.FullName)
                .Where(tag => !selected.Contains(tag, StringComparer.OrdinalIgnoreCase))
                .ToArray();
            list.ItemsSource = suggestions;
            list.IsVisible = suggestions.Length > 0;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch
        {
            if (!token.IsCancellationRequested)
            {
                list.ItemsSource = null;
                list.IsVisible = false;
            }
        }
        finally
        {
            if (include && ReferenceEquals(_includeSuggestionsCancellation, cancellation))
                _includeSuggestionsCancellation = null;
            if (!include && ReferenceEquals(_excludeSuggestionsCancellation, cancellation))
                _excludeSuggestionsCancellation = null;
            cancellation.Dispose();
        }
    }

    private static void Cancel(ref CancellationTokenSource? cancellation)
    {
        cancellation?.Cancel();
        cancellation?.Dispose();
        cancellation = null;
    }

    public void Dispose()
    {
        Cancel(ref _includeSuggestionsCancellation);
        Cancel(ref _excludeSuggestionsCancellation);
    }
}
