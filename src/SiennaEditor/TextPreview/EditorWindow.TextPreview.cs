using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using CFGBINManager;


using SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad.Chronicle;

namespace SiennaEditor;

public sealed partial class EditorWindow
{
    private PreviewDumpSettings dumpSettings = PreviewDumpSettings.Read();
    private TextPreviewWindow? textPreview;
    private PreviewFieldTarget? previewField;
    private ComboBox? previewNameStyle;

    private sealed record PreviewFieldTarget(EditorSession Session, CfgDocument Document, CfgRow Row,
        int RootIndex, IReadOnlyList<int> Path);
    private string previewFont = "font_def";

    private void TextPreviewClicked(object? sender, RoutedEventArgs args) => OpenTextPreview(null);

    private void PreviewFieldClicked(object? sender, RoutedEventArgs args)
    {
        if (sender is MenuItem { DataContext: FieldEdit { IsString: true } field })
            OpenTextPreview(field);
    }

    private void PreviewRecordClicked(object? sender, RoutedEventArgs args)
    {
        if (FindRecordText() is { } field) OpenTextPreview(field);
    }

    /// <summary>The text of the selected entry, or its first empty one when it has none written.</summary>
    private FieldEdit? FindRecordText() =>
        editors.FirstOrDefault(field => field is { IsString: true, IsNull: false, Text.Length: > 0 }) ??
        editors.FirstOrDefault(field => field.IsString);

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
        bool sameField = field is not null && ReferenceEquals(FindPreviewField(), field);
        if (!sameField)
            previewField = field is not null && current is { } choice && document is { } original && editors.Contains(field)
                ? new(active, original, choice.Row, field.RootIndex, field.Path)
                : null;
        bool fieldMode = previewField is not null;
        string? language = fieldMode ? ChronicleProfile.LanguageForPath(active.SourcePath) : null;
        previewFont = ChronicleProfile.FontForLanguage(language ?? ChronicleProfile.LanguageForCulture(UiText.SystemCulture));
        if (textPreview is not null)
        {
            textPreview.SetSource(!fieldMode, field is { IsNull: false } ? field.Text : null, previewFont, dumpSettings, newField: !sameField, language: language);
            textPreview.Activate();
            return textPreview;
        }
        string initialSpeaker = dumpSettings.Speaker ?? Translate("Ui.PreviewExampleSpeaker");
        var preview = new TextPreviewWindow(dumpSettings.RenderFps)
        {
            FontFamily = FontFamily,
            FontSize = FontSize,
            Speaker = initialSpeaker,
            SaveField = SavePreviewFieldAsync,
            Connect = () => _ = ShowSettingsAsync(openDumps: true)
        };
        UiPalette.BindWindow(preview);
        textPreview = preview;
        preview.Closed += (_, _) =>
        {
            textPreview = null;
            previewField = null;
            if (preview.Speaker != initialSpeaker || preview.Appearance != dumpSettings.Appearance)
                SavePreviewPreferences(dumpSettings with { Speaker = preview.Speaker, Appearance = preview.Appearance });
        };
        preview.SetSource(!fieldMode, field is { IsNull: false } ? field.Text : null, previewFont, dumpSettings, newField: fieldMode, language: language);
        preview.Show(this);
        return preview;
    }

    private void SavePreviewFrameRate(int fps) => SavePreviewPreferences(dumpSettings with { RenderFps = fps });

    private void SavePreviewPreferences(PreviewDumpSettings settings)
    {
        try
        {
            settings.Save();
            bool namesChanged = dumpSettings.NameStyle != settings.NameStyle;
            dumpSettings = settings;
            if (namesChanged) textPreview?.UpdateResources(settings);
            else textPreview?.SetPreferences(settings);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.WriteLine(error);
            Status.Text = Translate("Ui.CouldNotSaveTextPreviewSettings");
        }
    }

    private FieldEdit? FindPreviewField() =>
        previewField is { } target && ReferenceEquals(target.Session, active) && ReferenceEquals(target.Document, document)
        && ReferenceEquals(target.Row, current?.Row)
            ? editors.FirstOrDefault(field => field.RootIndex == target.RootIndex && field.Path.SequenceEqual(target.Path))
            : null;

    private void RefreshTextPreview()
    {
        if (FindPreviewField() is { IsString: true } field)
            textPreview?.UpdateField(field.IsNull ? null : field.Text);
    }

    private Task<bool> SavePreviewFieldAsync(string text) => RunAsync(Translate("Ui.Save"), () =>
    {
        if (previewField is not { } target || !sessions.Contains(target.Session) || !ReferenceEquals(target.Document, target.Session.Document))
            throw new InvalidOperationException(Translate("Ui.PreviewFieldUnavailable"));
        if (text.Contains('\0'))
            throw new ArgumentException(Translate("Ui.StringsCannotContainANULCharacter"));

        if (!ReferenceEquals(target.Session, active))
            ActivateSession(target.Session);
        if (!ReferenceEquals(target.Row, current?.Row))
        {
            ApplyFields();
            int ordinal = allRecords.FindIndex(record => ReferenceEquals(record.Row, target.Row));
            if (ordinal >= 0) FocusOrdinal(allRecords[ordinal].Ordinal);
        }
        if (FindPreviewField() is not { IsString: true } field)
            throw new InvalidOperationException(Translate("Ui.PreviewFieldUnavailable"));

        string prior = field.Text;
        bool wasNull = field.IsNull;
        try
        {
            field.Text = text;
            field.IsNull = false;
            ApplyFields();
        }
        catch
        {
            if (editors.Contains(field))
            {
                field.Text = prior;
                field.IsNull = wasNull;
            }
            throw;
        }

        return Task.CompletedTask;
    });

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

        var guides = new CheckBox { IsChecked = dumpSettings.ShowGuides };
        BindText(guides, ContentControl.ContentProperty, "Ui.ShowPreviewGuides");
        guides.IsCheckedChanged += (_, _) =>
            SavePreviewPreferences(dumpSettings with { ShowGuides = guides.IsChecked == true });

        var followSpeaker = new CheckBox { IsChecked = dumpSettings.FollowSpeaker };
        BindText(followSpeaker, ContentControl.ContentProperty, "Ui.FollowPreviewSpeaker");
        followSpeaker.IsCheckedChanged += (_, _) =>
            SavePreviewPreferences(dumpSettings with { FollowSpeaker = followSpeaker.IsChecked == true });

        var nameLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        BindText(nameLabel, TextBlock.TextProperty, "Ui.PreviewNameStyle");
        var international = new ComboBoxItem();
        var japanese = new ComboBoxItem();
        BindText(international, ContentControl.ContentProperty, "Ui.PreviewNamesInternational");
        BindText(japanese, ContentControl.ContentProperty, "Ui.PreviewNamesJapanese");
        var names = new ComboBox
        {
            Items = { international, japanese },
            SelectedIndex = (int)dumpSettings.NameStyle,
            IsEnabled = new PreviewDump(dumpSettings).HasNameSource
        };
        previewNameStyle = names;
        BindText(names, AutomationProperties.NameProperty, "Ui.PreviewNameStyle");
        names.SelectionChanged += (_, _) =>
        {
            if (names.IsEnabled && names.SelectedIndex is 0 or 1)
                SavePreviewPreferences(dumpSettings with { NameStyle = (PreviewNameStyle)names.SelectedIndex });
        };
        var nameRow = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 12, Children = { nameLabel, names }
        };

        var frameRate = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 12,
            Children = { rateLabel, rate }
        };
        return new StackPanel
        {
            Margin = new Thickness(22), Spacing = 8, VerticalAlignment = VerticalAlignment.Top,
            Children = { frameRate, alwaysOnTop, guides, followSpeaker, nameRow }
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
                if (previewNameStyle is { } names) names.IsEnabled = new PreviewDump(next).HasNameSource;
                textPreview?.UpdateResources(dumpSettings);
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