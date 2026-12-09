using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PictureMobver.App.Configuration;

namespace PictureMobver.App.Features.Shell;

internal static class AppThemeSettingsDialog
{
    public static async Task<AppThemeSettings?> ShowAsync(Window owner, AppThemeSettings current)
    {
        var dialog = new Window
        {
            Title = "Application appearance",
            Width = 440,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = AppThemeManager.GetBrush("SurfaceBrush", "#1C1F25"),
            Foreground = AppThemeManager.GetBrush("PrimaryTextBrush", "#E8EAF0")
        };

        var content = new StackPanel { Margin = new Thickness(22), Spacing = 14 };
        content.Children.Add(new TextBlock
        {
            Text = "Appearance",
            FontSize = 20,
            FontWeight = FontWeight.Bold
        });
        content.Children.Add(new TextBlock
        {
            Text = "Choose the application colour scheme and accent colour. The change is applied immediately after saving.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = AppThemeManager.GetBrush("SecondaryTextBrush", "#AAB0BC")
        });

        content.Children.Add(new TextBlock { Text = "Application theme", FontWeight = FontWeight.SemiBold });
        var theme = new ComboBox
        {
            ItemsSource = new[] { "Dark", "Light" },
            SelectedItem = current.Theme,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MinHeight = 36
        };
        content.Children.Add(theme);

        content.Children.Add(new TextBlock { Text = "Accent colour", FontWeight = FontWeight.SemiBold });
        var accent = new ComboBox
        {
            ItemsSource = new[] { "Blue", "Violet", "Teal" },
            SelectedItem = current.Accent,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MinHeight = 36
        };
        content.Children.Add(accent);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 8, 0, 0)
        };
        var cancel = new Button { Content = "Cancel", MinWidth = 92 };
        cancel.Click += (_, _) => dialog.Close(false);
        var save = new Button { Content = "Save", MinWidth = 92, IsDefault = true };
        save.Click += (_, _) => dialog.Close(true);
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        content.Children.Add(buttons);
        dialog.Content = content;

        if (!await dialog.ShowDialog<bool>(owner))
            return null;

        return current with
        {
            Theme = theme.SelectedItem?.ToString() == "Light" ? "Light" : "Dark",
            Accent = accent.SelectedItem?.ToString() switch
            {
                "Violet" => "Violet",
                "Teal" => "Teal",
                _ => "Blue"
            }
        };
    }
}
