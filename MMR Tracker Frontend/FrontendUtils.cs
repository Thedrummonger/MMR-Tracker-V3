using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace MMR_Tracker_Frontend;

internal static class FrontendUtils
{
    public const string DefaultFont = "Arial, 9pt";

    public static (FontFamily Family, double Size) GetFont(TrackerUiOptions options)
    {
        var parts = (options.WinformData.FormFont ?? DefaultFont).Split(',');
        var family = string.IsNullOrWhiteSpace(parts[0]) ? "Arial" : parts[0].Trim();
        var size = parts.Length > 1 && double.TryParse(parts[1].Trim().Replace("pt", ""),
            NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && double.IsFinite(parsed)
            ? Math.Max(6, parsed) : 9;
        return (new FontFamily(family), size * 96 / 72);
    }

    public static void ApplyFont(TemplatedControl control, TrackerUiOptions options)
    {
        var font = GetFont(options);
        control.FontFamily = font.Family;
        control.FontSize = font.Size;
    }

    public static MenuItem Menu(string text, Func<Task> action = null)
    {
        var item = new MenuItem { Header = text };
        if (action is not null) item.Click += async (_, e) =>
        {
            e.Handled = true;
            await action();
        };
        return item;
    }

    public static MenuItem CheckedMenu(string text, bool value, Func<Task> action)
    {
        var item = Menu(text, action);
        item.Icon = new TextBlock { Text = value ? "✓" : string.Empty };
        return item;
    }

    public static IDataTemplate TextTemplate<T>(Func<T, string> text) =>
        new FuncDataTemplate<T>((value, _) => new TextBlock { Text = value is null ? string.Empty : text(value) });

    public static FilePickerFileType[] FileTypes(string filter)
    {
        var parts = filter.Split('|');
        return Enumerable.Range(0, parts.Length / 2).Select(index => new FilePickerFileType(parts[index * 2])
        {
            Patterns = parts[index * 2 + 1].Split(';').Select(x => x == "*.*" ? "*" : x).ToArray(),
        }).ToArray();
    }

    public static async Task<string> OpenFile(Window owner, string title, string filter)
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title, AllowMultiple = false, FileTypeFilter = FileTypes(filter),
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    public static async Task<string> SaveFile(Window owner, string path)
    {
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save Tracker", SuggestedFileName = string.IsNullOrEmpty(path) ? "tracker.mmrtsav" : Path.GetFileName(path),
            DefaultExtension = "mmrtsav", FileTypeChoices = FileTypes("MMRT Save File|*.mmrtsav"),
            ShowOverwritePrompt = true,
        });
        return file?.TryGetLocalPath();
    }
}

internal enum TrackerDialogResult { Cancel, OK, Yes, No }

internal static class TrackerDialog
{
    public static Task<TrackerDialogResult> Show(Window owner, string text, string title = "Tracker",
        params TrackerDialogResult[] buttons)
    {
        if (buttons.Length == 0) buttons = [TrackerDialogResult.OK];
        var dialog = new Window
        {
            Title = title, Width = 520, Height = 260, MinWidth = 300, MinHeight = 180,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
        };
        var panel = new DockPanel { Margin = new Thickness(12), LastChildFill = true };
        var actions = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(actions, Dock.Bottom);
        foreach (var result in buttons)
        {
            var button = new Button { Content = result.ToString(), MinWidth = 75,
                IsDefault = result == buttons[0], IsCancel = result == TrackerDialogResult.Cancel };
            button.Click += (_, _) => dialog.Close(result);
            actions.Children.Add(button);
        }
        panel.Children.Add(actions);
        panel.Children.Add(new ScrollViewer { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap } });
        dialog.Content = panel;
        return dialog.ShowDialog<TrackerDialogResult>(owner);
    }

    public static async Task ShowText(Window owner, string text, string title)
    {
        var dialog = new Window { Title = title, Width = 760, Height = 620,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        dialog.Content = new TextBox { Text = text, IsReadOnly = true, AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap, FontFamily = FontFamily.Parse("monospace"),
            [ScrollViewer.HorizontalScrollBarVisibilityProperty] = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            [ScrollViewer.VerticalScrollBarVisibilityProperty] = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        await dialog.ShowDialog(owner);
    }
}
