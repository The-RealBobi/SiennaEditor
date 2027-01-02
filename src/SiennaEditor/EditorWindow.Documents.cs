using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CFGBINManager;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;

namespace SiennaEditor;

public sealed partial class EditorWindow
{
    private readonly ComboBox Profiles = new() { MinWidth = 260, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
    private Window? settingsWindow;

    private async void SettingsClicked(object? sender, RoutedEventArgs args) => await ShowSettingsAsync();

    private TabControl? settingsTabs;

    private async Task ShowSettingsAsync(bool openDumps = false)
    {
        if (settingsWindow is not null)
        {
            if (openDumps && settingsTabs is not null) settingsTabs.SelectedIndex = 1;
            settingsWindow.Activate();
            return;
        }
        var language = new ComboBox { ItemsSource = UiText.Languages, SelectedItem = UiText.CurrentLanguage };
        Avalonia.Automation.AutomationProperties.SetAutomationId(language, "interface-language");
        BindText(language, Avalonia.Automation.AutomationProperties.NameProperty, "Ui.Language");
        var languageLabel = new TextBlock { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        BindText(languageLabel, TextBlock.TextProperty, "Ui.Language");
        var languageRow = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 12,
            Children = { languageLabel, language }
        };
        var dialog = new Window
        {
            Width = 570, Height = 540, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FontFamily = FontFamily, FontSize = FontSize
        };
        settingsWindow = dialog;
        UiPalette.BindWindow(dialog);
        BindText(dialog, TitleProperty, "Ui.Settings");
        var tags = new CheckBox { IsChecked = active.UseTags };
        BindText(tags, ContentControl.ContentProperty, "Ui.UseFieldTags");
        bool restoringTags = false;
        tags.IsCheckedChanged += async (_, _) =>
        {
            if (restoringTags) return;
            await RunAsync(Translate("Ui.FieldTags"), () => { ApplyFields(); active.UseTags = tags.IsChecked == true; BuildFields(); return Task.CompletedTask; });
            restoringTags = true; tags.IsChecked = active.UseTags; restoringTags = false;
        };
        var load = new Button();
        BindText(load, ContentControl.ContentProperty, "Ui.ImportStructureEllipsis");
        var reload = new Button();
        BindText(reload, ContentControl.ContentProperty, "Ui.ReloadStructures");
        BindText(reload, ToolTip.TipProperty, "Ui.ReadStructureCatalogsFromDataAndApply");
        var settingsStatus = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Opacity = 0.7, FontSize = 12, MaxHeight = 80 };
        var statusBinding = settingsStatus.Bind(TextBlock.TextProperty, Status.GetObservable(TextBlock.TextProperty));
        var close = new Button { HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };
        BindText(close, ContentControl.ContentProperty, "Ui.Close");
        var tagsLabel = new TextBlock { FontWeight = Avalonia.Media.FontWeight.SemiBold, FontSize = 16 };
        BindText(tagsLabel, TextBlock.TextProperty, "Ui.NamedFields");
        Avalonia.Automation.AutomationProperties.SetAutomationId(reload, "reload-structures");
        Avalonia.Automation.AutomationProperties.SetAutomationId(Profiles, "structure-profiles");
        Avalonia.Automation.AutomationProperties.SetAutomationId(dialog, "settings");
        load.Click += (_, _) => { dialog.Close(); StructureClicked(this, new RoutedEventArgs()); };
        close.Click += (_, _) => dialog.Close();
        var content = new StackPanel
        {
            Margin = new Avalonia.Thickness(22), Spacing = 14, Children =
            {
                languageRow, BuildThemeSettings(), BuildAssociationSettings(), tagsLabel, tags, Profiles,
                new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 10, Children = { load, reload } },
                settingsStatus, close
            }
        };
        reload.Click += async (_, _) =>
        {
            await RunAsync(Translate("Ui.ReloadStructures"), ReloadStructuresAsync, [Workspace, content]);
        };
        var version = new TextBlock
        {
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            Margin = new Avalonia.Thickness(22, 0, 22, 16), Opacity = 0.7, FontSize = 12
        };
        Avalonia.Automation.AutomationProperties.SetAutomationId(version, "app-version");
        BindText(version, TextBlock.TextProperty, "Ui.Version",
            typeof(Program).Assembly.GetName().Version!.ToString(3));
        var generalContent = new Grid { RowDefinitions = new("*,Auto") };
        generalContent.Children.Add(new ScrollViewer { Content = content });
        Grid.SetRow(version, 1);
        generalContent.Children.Add(version);
        var general = new TabItem { Content = generalContent };
        var dumps = new TabItem { Content = BuildDumpsTab(dialog) };
        BindText(general, TabItem.HeaderProperty, "Ui.General");
        BindText(dumps, TabItem.HeaderProperty, "Ui.Dumps");
        settingsTabs = new TabControl
        {
            Items =
            {
                general, dumps,
                new TabItem { Header = "TextPreview", Content = BuildTextPreviewTab() }
            },
            SelectedIndex = openDumps ? 1 : 0
        };
        dialog.Content = settingsTabs;
        language.SelectionChanged += (_, _) =>
        {
            if (language.SelectedItem is not UiText.Language selected || selected == UiText.CurrentLanguage) return;
            try
            {
                UiText.Change(selected);
                textPreview?.UpdateResources(dumpSettings);
                foreach (var session in sessions)
                {
                    if (session.SourcePath.Length != 0 || ReferenceEquals(session, active)) continue;
                    session.Title = (session.Dirty ? "* " : "") + session.UnsavedName;
                }
                UpdateTitle();
                foreach (var branch in branches) branch.UpdateLanguage();
                foreach (var field in editors) field.UpdateLanguage();
                Status.Text = "";
                if (FindPanel.IsVisible) RefreshFindResults();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.WriteLine(error);
                Status.Text = Translate("Ui.CouldNotSaveTheLanguagePreference");
                language.SelectedItem = UiText.CurrentLanguage;
            }
        };
        dialog.Closed += (_, _) =>
        {
            statusBinding.Dispose();
            previewNameStyle = null;
            if (Profiles.Parent is Panel panel) panel.Children.Remove(Profiles);
            dialog.Content = null; settingsWindow = null; settingsTabs = null;
        };
        await dialog.ShowDialog(this);
    }

    private static Control BuildAssociationSettings()
    {
        var register = new Button { IsEnabled = DocumentFileAssociation.CanRegister };
        BindText(register, ContentControl.ContentProperty, "Ui.RegisterFileAssociations");
        var feedback = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap, IsVisible = false };
        if (!register.IsEnabled)
            BindText(register, ToolTip.TipProperty, "Ui.FileAssociationsRequireDistribution");
        register.Click += async (_, _) =>
        {
            register.IsEnabled = false;
            feedback.IsVisible = false;
            try
            {
                await DocumentFileAssociation.RegisterAsync();
                feedback.Text = Translate("Ui.FileAssociationsRegistered");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                System.Security.SecurityException or System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                System.Diagnostics.Trace.WriteLine(error);
                feedback.Text = Translate("Ui.CouldNotRegisterFileAssociations");
            }
            finally
            {
                register.IsEnabled = true;
                feedback.IsVisible = true;
            }
        };
        return new StackPanel { Spacing = 6, Children = { register, feedback } };
    }

    private Control BuildThemeSettings()
    {
        var label = new TextBlock { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        BindText(label, TextBlock.TextProperty, "Ui.ThemeColor");
        var color = new ColorPicker
        {
            Color = Avalonia.Media.Color.Parse(UiPalette.Seed ?? UiPalette.DefaultSeed),
            IsAlphaEnabled = false,
            IsHexInputVisible = false
        };
        BindText(color, Avalonia.Automation.AutomationProperties.NameProperty, "Ui.ThemeColor");
        Avalonia.Automation.AutomationProperties.SetAutomationId(color, "theme-color");
        color.TemplateApplied += (_, _) =>
        {
            if (color.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button.Flyout is not null) is { } opener)
                BindText(opener, Avalonia.Automation.AutomationProperties.NameProperty, "Ui.ThemeColor");
        };
        var apply = new Button();
        Avalonia.Automation.AutomationProperties.SetAutomationId(apply, "apply-theme");
        BindText(apply, ContentControl.ContentProperty, "Ui.Apply");
        var reset = new Button();
        BindText(reset, ContentControl.ContentProperty, "Ui.RestoreColor");
        var error = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap, IsVisible = false };

        apply.Click += (_, _) => SaveTheme(color.Color);
        reset.Click += (_, _) => SaveTheme(null);
        void SaveTheme(Avalonia.Media.Color? selected)
        {
            try
            {
                UiPalette.Save(selected);
                color.Color = Avalonia.Media.Color.Parse(UiPalette.Seed ?? UiPalette.DefaultSeed);
                error.IsVisible = false;
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.WriteLine(failure);
                error.Text = Translate("Ui.CouldNotSaveTheme");
                error.IsVisible = true;
            }
        }

        return new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new StackPanel
                {
                    Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 12,
                    Children = { label, color, apply, reset }
                },
                error
            }
        };
    }

    private void StoreNavigation()
    {
        active.Search = Search.Text ?? "";
        active.SelectedOrdinal = current?.Ordinal ?? -1;
        active.NavigationSaved = true;
        active.Expanded.Clear();
        foreach (var branch in branches.Where(branch => branch.IsExpanded)) active.Expanded.Add(branch.Key);
    }

    private void ActivateSession(EditorSession session)
    {
        if (ReferenceEquals(active, session)) return;
        searchDelay?.Cancel(); ApplyFields(); StoreNavigation();
        active = session;
        changing = true; Tabs.SelectedItem = session; Search.Text = session.Search; changing = false;
        SetProfiles(); RebuildRecords();
        matching = allRecords.Where(item => Matches(item, session.Search)).ToList();
        if (session.NavigationSaved)
            foreach (var branch in branches) branch.IsExpanded = session.Expanded.Contains(branch.Key);
        IncludeMatches(session.Search.Length > 0); ShowPage();
        if (branches.FirstOrDefault(branch => branch.Record?.Ordinal == session.SelectedOrdinal) is { } selected) FocusBranch(selected);
        UpdateTitle(); UpdateControls();
    }

    private void TabChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (changing || Tabs.SelectedItem is not EditorSession selected || ReferenceEquals(active, selected)) return;
        try
        {
            if (busy) throw new InvalidOperationException(Translate("Ui.WaitForTheCurrentOperationBeforeSwitching"));
            ActivateSession(selected);
        }
        catch (Exception error)
        {
            changing = true; Tabs.SelectedItem = sessions.Contains(active) ? active : null; changing = false;
            Status.Text = Translate("Ui.CannotSwitchFile") + error.Message;
        }
    }

    private async Task CloseSessionAsync(EditorSession session)
    {
        if (busy || !sessions.Contains(session)) return;
        bool selected = ReferenceEquals(active, session);
        if (selected)
        {
            try { ApplyFields(); }
            catch (Exception error) { Status.Text = Translate("Ui.CannotCloseFile") + error.Message; return; }
        }
        string name = session.SourcePath.Length == 0 ? session.UnsavedName : Path.GetFileName(session.SourcePath);
        if ((selected ? HasChanges : session.Dirty) && !await AskAsync(Translate("Ui.UnsavedChanges"), Translate("Ui.DiscardChangesAndClose", name), Translate("Ui.DiscardAndClose"))) return;
        int index = sessions.IndexOf(session);
        changing = true; sessions.Remove(session); changing = false;
        if (selected)
        {
            editors.Clear(); current = null; dirty = false;
            if (sessions.Count > 0) ActivateSession(sessions[Math.Min(index, sessions.Count - 1)]);
            else
            {
                active = new EditorSession(session.CatalogRoot, session.Catalog, session.CatalogName);
                changing = true; Search.Text = ""; changing = false;
                RebuildRecords(); SetProfiles(); UpdateTitle();
            }
        }
        else { changing = true; Tabs.SelectedItem = active; changing = false; }
    }

    private async void CloseTabClicked(object? sender, RoutedEventArgs args)
    {
        args.Handled = true;
        if (sender is Button { DataContext: EditorSession session }) await CloseSessionAsync(session);
    }
    private async void CloseActiveClicked(object? sender, RoutedEventArgs args) => await CloseSessionAsync(active);
    private void ExitClicked(object? sender, RoutedEventArgs args) => Close();

    private void UpdateControls()
    {
        bool previous = changing; changing = true;
        FieldHeader.ColumnDefinitions = new ColumnDefinitions(active.IsAuthoring ? "100,220,*" : "0,220,*");
        TypeHeader.IsVisible = active.IsAuthoring;
        RootAdd.IsEnabled = document?.Format == BinaryFormat.T2b;
        AddValue.IsEnabled = document?.Format == BinaryFormat.T2b && current is not null && current.Row.Values.Count < 255;
        UndoAction.IsEnabled = document is not null && (active.History.Undo is not null || editors.Any(field => field.IsChanged));
        RedoAction.IsEnabled = active.History.Redo is not null && !editors.Any(field => field.IsChanged);
        changing = previous;
    }

    private async Task WriteDocumentAsync(string path, bool cfg, bool markSaved)
    {
        if (document is null) throw new InvalidOperationException(Translate("Ui.OpenAFileBeforeSaving"));
        ApplyFields(); int ordinal = current?.Ordinal ?? -1;
        CheckDestination(path, cfg);
        byte[] bytes = await Task.Run(() => cfg ? Encoding.UTF8.GetBytes(ExportProvenance.MarkCfg(CfgTextCodec.WriteReadable(document))) : BinCodec.Write(document));
        if (!cfg) ExportProvenance.MarkT2b(bytes);
        int? valueWidth = document.T2bValueWidth;
        CfgDocument saved = await Task.Run(() => cfg ? CfgTextCodec.Read(Encoding.UTF8.GetString(bytes), catalog)
            : valueWidth is int width ? BinCodec.Read(bytes, catalog, width) : BinCodec.Read(bytes, catalog));
        _ = saved.GetRecordTree();
        await Task.Run(() => AtomicWrite(path, bytes));
        if (markSaved)
        {
            document = saved; dirty = false; sourcePath = Path.GetFullPath(path);
            RebuildRecords(); FocusOrdinal(ordinal); UpdateTitle();
        }
    }

    private void CheckDestination(string path, bool cfg)
    {
        string extension = Path.GetExtension(path);
        if (cfg ? !extension.Equals(".cfg", StringComparison.OrdinalIgnoreCase) : !DocumentFiles.IsBinaryFile(path))
            throw new IOException(cfg ? Translate("Ui.ChooseAFilenameEndingInCfgFor") : Translate("Ui.ChooseAFilenameEndingInBinFor"));
        string fullPath = Path.GetFullPath(path);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (structureFiles.Any(file => string.Equals(file.Path, fullPath, comparison))
            || cfg && string.Equals(Path.GetDirectoryName(fullPath), Path.GetFullPath(dataDirectory), comparison))
            throw new IOException(Translate("Ui.ThatDestinationIsReservedForStructureCatalogs"));
        if (sessions.Any(session => !ReferenceEquals(session, active) && string.Equals(session.SourcePath, fullPath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)))
            throw new IOException(Translate("Ui.ThatDestinationIsOpenInATab"));
    }

    private async Task<bool> SaveCurrentAsync()
    {
        if (document is null) { Status.Text = Translate("Ui.OpenAFileBeforeSaving"); return false; }
        if (sourcePath.Length == 0) { await SaveAsAsync(); return !HasChanges; }
        await WriteDocumentAsync(sourcePath, Path.GetExtension(sourcePath).Equals(".cfg", StringComparison.OrdinalIgnoreCase), true);
        return true;
    }
    private async void SaveClicked(object? sender, RoutedEventArgs args) => await RunAsync(Translate("Ui.Save"), async () => { await SaveCurrentAsync(); });
    private async void SaveAllClicked(object? sender, RoutedEventArgs args) => await RunAsync(Translate("Ui.SaveAll77"), SaveAllAsync);

    private async Task SaveAllAsync()
    {
        ApplyFields(); var selected = active;
        try
        {
            foreach (var session in sessions.Where(session => session.Dirty).ToArray())
            {
                ActivateSession(session);
                if (!await SaveCurrentAsync()) return;
            }
        }
        finally { ActivateSession(selected); }
    }

    private async void NewClicked(object? sender, RoutedEventArgs args) => await NewDocumentAsync();

    private Task NewDocumentAsync() => RunAsync(Translate("Ui.New"), () =>
    {
        ApplyFields();
        var session = new EditorSession(catalogRoot, catalog, catalogName)
        { Document = CfgDocument.CreateT2b(catalog), IsAuthoring = true, Dirty = true };
        sessions.Add(session); ActivateSession(session);
        return Task.CompletedTask;
    });

}
