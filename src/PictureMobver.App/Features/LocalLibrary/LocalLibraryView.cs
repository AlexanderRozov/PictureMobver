using Avalonia.Controls;

namespace PictureMobver.App.Features.LocalLibrary;

/// <summary>
/// Immutable bundle of the local-library view elements. The presenter owns behavior;
/// the window only exposes its named controls through this record.
/// </summary>
internal sealed record LocalLibraryView(
    ListBox ImageList,
    Image PreviewImage,
    WrapPanel ProviderTagsPanel,
    WrapPanel LocalTagsPanel,
    TextBox LocalTagInput,
    Button AddLocalTagButton,
    ListBox LocalTagSuggestions,
    TextBox IncludeTagInput,
    Button AddIncludeTagButton,
    ListBox IncludeTagSuggestions,
    WrapPanel IncludedTagChips,
    TextBox ExcludeTagInput,
    Button AddExcludeTagButton,
    ListBox ExcludeTagSuggestions,
    WrapPanel ExcludedTagChips,
    TextBlock SourceLabel,
    TextBlock QueueLabel,
    TextBlock StatusLabel,
    TextBlock FileInfoLabel,
    Button OpenSourceButton,
    Button RescanButton,
    Button PreviousButton,
    Button SkipButton,
    Button UndoButton,
    Button RetouchButton,
    Button RetouchSelectedButton,
    Button AddDestinationButton,
    Button DuplicateFinderButton,
    StackPanel DestinationButtons,
    ComboBox ModeComboBox,
    TextBox SearchBox,
    Slider UiScaleLocalSlider);
