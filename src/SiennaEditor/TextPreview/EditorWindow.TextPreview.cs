using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;


using SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad.Chronicle;

namespace SiennaEditor;

public sealed partial class EditorWindow
{
    private PreviewDumpSettings dumpSettings = PreviewDumpSettings.Read();
    private TextPreviewWindow? textPreview;
    private FieldEdit? previewField;
    private string previewFont = "font_def";

    private void TextPreviewClicked(object? sender, RoutedEventArgs args) => OpenTextPreview(null);

    private void PreviewFieldClicked(object? sender, RoutedEventArgs args)
    {
        if (sender is MenuItem { DataContext: FieldEdit { IsString: true } field })
            OpenTextPreview(field);
    }

    private void PreviewMenuLoaded(object? sender, RoutedEventArgs args)
    {
        if (sender is MenuItem item) BindText(item, MenuItem.HeaderProperty, "Ui.Preview");
    }

    private void PreviewValueLoaded(object? sender, RoutedEventArgs args)
    {
        if (sender is not TextBox { DataContext: FieldEdit field } value) return;
        var originalMenu = value.ContextMenu;
        var originalFlyout = value.ContextFlyout;
        var preview = new MenuItem();
        BindText(preview, MenuItem.HeaderProperty, "Ui.Preview");
        preview.Click += (_, _) => OpenTextPreview(field);
        var cut = new MenuItem();
        BindText(cut, MenuItem.HeaderProperty, "Ui.Cut");
        cut.Click += (_, _) => value.Cut();
        var copy = new MenuItem();
        BindText(copy, MenuItem.HeaderProperty, "Ui.Copy");
        copy.Click += (_, _) => value.Copy();
        var paste = new MenuItem();
        BindText(paste, MenuItem.HeaderProperty, "Ui.Paste");
        paste.Click += (_, _) => value.Paste();
        var selectAll = new MenuItem();
        BindText(selectAll, MenuItem.HeaderProperty, "Ui.SelectAll");
        selectAll.Click += (_, _) => value.SelectAll();
        var menu = new ContextMenu { Items = { preview, new Separator(), cut, copy, paste, selectAll } };
        menu.Opening += (_, _) =>
        {
            cut.IsEnabled = value.CanCut;
            copy.IsEnabled = value.CanCopy;
            paste.IsEnabled = value.CanPaste;
            selectAll.IsEnabled = !string.IsNullOrEmpty(value.Text);
        };

        void SetMenu()
        {
            value.ContextMenu = field.IsString ? menu : originalMenu;
            value.ContextFlyout = field.IsString ? null : originalFlyout;
        }

        void FieldKindChanged(object? _, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(FieldEdit.IsString)) SetMenu();
        }

        void Unloaded(object? _, RoutedEventArgs args)
        {
            field.PropertyChanged -= FieldKindChanged;
            value.Unloaded -= Unloaded;
            value.ContextMenu = originalMenu;
            value.ContextFlyout = originalFlyout;
        }

        field.PropertyChanged += FieldKindChanged;
        value.Unloaded += Unloaded;
        SetMenu();
    }

    private TextPreviewWindow OpenTextPreview(FieldEdit? field)
    {
        previewField = field;
        previewFont = field is null ? "font_def" : ChronicleProfile.FontForPath(active.SourcePath);
        if (textPreview is not null)
        {
            textPreview.SetSource(field is null, field is { IsNull: false } ? field.Text : null, previewFont, dumpSettings);
            textPreview.Activate();
            return textPreview;
        }
        string initialSpeaker = dumpSettings.Speaker ?? Translate("Ui.PreviewExampleSpeaker");
        var preview = new TextPreviewWindow(dumpSettings.RenderFps)
        {
            RequestedThemeVariant = ActualThemeVariant,
            Background = Background,
            Foreground = Foreground,
            FontFamily = FontFamily,
            FontSize = FontSize,
            Speaker = initialSpeaker,
            Connect = () => _ = ShowSettingsAsync(openDumps: true)
        };
        textPreview = preview;
        preview.Closed += (_, _) =>
        {
            textPreview = null;
            previewField = null;
            if (preview.Speaker != initialSpeaker)
                SavePreviewPreferences(dumpSettings with { Speaker = preview.Speaker });
        };
        preview.SetSource(field is null, field is { IsNull: false } ? field.Text : null, previewFont, dumpSettings);
        preview.Show(this);
        return preview;
    }

    private void SavePreviewFrameRate(int fps) => SavePreviewPreferences(dumpSettings with { RenderFps = fps });

    private void SavePreviewPreferences(PreviewDumpSettings settings)
    {
        try
        {
            settings.Save();
            dumpSettings = settings;
            textPreview?.SetPreferences(settings);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.WriteLine(error);
            Status.Text = Translate("Ui.CouldNotSaveTextPreviewSettings");
        }
    }

    private void RefreshTextPreview()
    {
        if (textPreview is null || previewField is null || !editors.Contains(previewField)) return;
        textPreview.UpdateField(previewField is { IsString: true, IsNull: false } field ? field.Text : null);
    }

    private Control BuildTextPreviewTab()
    {
        var rate = new NumericUpDown
        {
            Minimum = PreviewDumpSettings.MinimumRenderFps,
            Maximum = PreviewDumpSettings.MaximumRenderFps,
            Increment = 1, FormatString = "0", Width = 112, Value = dumpSettings.RenderFps,
            VerticalAlignment = VerticalAlignment.Center
        };
        BindText(rate, AutomationProperties.NameProperty, "Ui.PreviewFrameRateFPS");
        var rateLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        BindText(rateLabel, TextBlock.TextProperty, "Ui.PreviewFrameRateFPS");
        rate.ValueChanged += (_, _) =>
        {
            if (rate.Value is decimal value)
            {
                int fps = Math.Clamp((int)Math.Round(value, MidpointRounding.AwayFromZero),
                    PreviewDumpSettings.MinimumRenderFps, PreviewDumpSettings.MaximumRenderFps);
                if (rate.Value != fps) rate.Value = fps;
                if (dumpSettings.RenderFps != fps) SavePreviewFrameRate(fps);
            }
        };
        var alwaysOnTop = new CheckBox
        {
            IsChecked = dumpSettings.AlwaysOnTop
        };
        BindText(alwaysOnTop, ContentControl.ContentProperty, "Ui.KeepPreviewOnTop");
        alwaysOnTop.IsCheckedChanged += (_, _) =>
        {
            bool enabled = alwaysOnTop.IsChecked == true;
            if (enabled != dumpSettings.AlwaysOnTop)
                SavePreviewPreferences(dumpSettings with { AlwaysOnTop = enabled });
        };

        var frameRate = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 12,
            Children = { rateLabel, rate }
        };
        return new StackPanel
        {
            Margin = new Thickness(22), Spacing = 8, VerticalAlignment = VerticalAlignment.Top,
            Children = { frameRate, alwaysOnTop }
        };
    }

    private Control BuildDumpsTab(Window dialog)
    {
        var errors = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var apply = new Button { HorizontalAlignment = HorizontalAlignment.Right };
        BindText(apply, ContentControl.ContentProperty, "Ui.Apply");
        var location = new TextBox { Text = dumpSettings.Folders.FirstOrDefault(PreviewDump.HasPackedAssets)
            ?? dumpSettings.Folders.FirstOrDefault() ?? "" };
        AutomationProperties.SetName(location, ChronicleProfile.Game);
        var browse = new Button { Content = "…" };
        BindText(browse, AutomationProperties.NameProperty, "Ui.BrowseButton");
        browse.Click += async (_, _) =>
        {
            var picked = await dialog.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = Translate("Ui.SelectGameResourcesFolder")
            });
            if (picked.FirstOrDefault()?.TryGetLocalPath() is { } path) location.Text = path;
        };
        var row = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 8 };
        row.Children.Add(new TextBlock { Text = ChronicleProfile.Game, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(location, 1);
        Grid.SetColumn(browse, 2);
        row.Children.Add(location);
        row.Children.Add(browse);
        StackPanel content = new()
        {
            Margin = new Thickness(22), Spacing = 14, Children = { row, errors, apply }
        };
        CancelWhenClosed(dialog, out var closeToken);
        apply.Click += async (_, _) =>
        {
            string selected = location.Text?.Trim() ?? "";
            var next = dumpSettings with { Folders = selected.Length == 0 ? [] : [selected] };
            content.IsEnabled = false;
            errors.Text = "";
            try
            {
                if (!next.IsEmpty)
                {
                    using var validated = await Task.Run(() => ChronicleAssets.Load(next, previewFont, closeToken), closeToken);
                }
                closeToken.ThrowIfCancellationRequested();
                next = dumpSettings with { Folders = next.Folders };
                next.Save();
                dumpSettings = next;
                if (textPreview is { } preview)
                    preview.SetSource(previewField is null, previewField is { IsNull: false } field ? field.Text : null, previewFont, dumpSettings);
                if (textPreview?.IsVisible == true) dialog.Close();
            }
            catch (OperationCanceledException) when (closeToken.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (closeToken.IsCancellationRequested) return;
                System.Diagnostics.Trace.WriteLine(error);
                errors.Text = error is InvalidDataException ? error.Message :
                    Translate("Ui.CouldNotConnectTheGameResources");
            }
            finally
            {
                if (!closeToken.IsCancellationRequested) content.IsEnabled = true;
            }
        };
        return content;

    }

    private static void CancelWhenClosed(Window dialog, out CancellationToken token)
    {
        var source = new CancellationTokenSource();
        token = source.Token;
        dialog.Closed += (_, _) => { source.Cancel(); source.Dispose(); };
    }
}
