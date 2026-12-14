using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using CFGBINManager;

namespace SiennaEditor;

internal sealed record RecordChoice(int Ordinal, CfgRow Row, string? ListName, int ListIndex);

public sealed partial class EditorWindow : Window
{
    private static FilePickerFileType DocumentFileType => new(Translate("Ui.BINAndCFGFiles"))
    { Patterns = DocumentFiles.AssociatedExtensions.Select(extension => "*" + extension).Append("*bin").ToArray() };
    private static FilePickerFileType AllFiles => new(Translate("Ui.AllFiles")) { Patterns = ["*"] };
    private readonly ObservableCollection<EditorSession> sessions = [];
    private EditorSession active;
    private StructureCatalog catalogRoot { get => active.CatalogRoot; set => active.CatalogRoot = value; }
    private StructureCatalog catalog { get => active.Catalog; set => active.Catalog = value; }
    private CfgDocument? document { get => active.Document; set => active.Document = value; }
    private string sourcePath { get => active.SourcePath; set => active.SourcePath = value; }
    private string catalogName { get => active.CatalogName; set => active.CatalogName = value; }
    private bool dirty { get => active.Dirty; set => active.Dirty = value; }
    private List<RecordChoice> allRecords = [];
    private List<RecordChoice> matching = [];
    private List<RecordBranch> branches = [];
    private List<RecordBranch> visibleBranches = [];
    private HashSet<RecordBranch> includedBranches = [];
    private readonly ObservableCollection<FieldEdit> editors = [];
    private RecordChoice? current;
    private bool changing = true;
    private bool operationInProgress;
    private bool busy
    {
        get => operationInProgress;
        set
        {
            if (operationInProgress == value) return;
            operationInProgress = value;
            if (!value) Avalonia.Threading.Dispatcher.UIThread.Post(() => BecameIdle?.Invoke());
        }
    }

    internal bool IsBusy => busy;
    internal event Action? BecameIdle;
    private bool allowClose;
    private bool HasChanges => dirty || editors.Any(edit => edit.IsChanged || edit.IsLabelChanged);

    public EditorWindow()
    {
        LoadStructures();
        var choice = structureChoices[0];
        active = new EditorSession(choice.File.Root, choice.Catalog, Path.GetFileName(choice.File.Path))
        { Document = CfgDocument.CreateT2b(choice.Catalog), IsAuthoring = true };
        InitializeComponent();
        Tabs.AddHandler(PointerPressedEvent, TabContextPressed, RoutingStrategies.Tunnel);
        findDelay.Tick += (_, _) => RefreshFindResults();
        FindPanel.AddHandler(KeyDownEvent, FindPanelKeyDown, RoutingStrategies.Tunnel);
        Tabs.ItemsSource = sessions;
        sessions.Add(active); Tabs.SelectedItem = active;
        Fields.ItemsSource = editors;
        Profiles.SelectionChanged += ProfileChanged;
        AddContext.AddHandler(PointerPressedEvent, AddContextPressed, RoutingStrategies.Tunnel);
        AddContext.AddHandler(KeyDownEvent, AddContextKeyDown, RoutingStrategies.Tunnel);
        SetProfiles(); RebuildRecords(); UpdateControls();
        Status.Text = catalogLoadErrors.Length == 0 ? "" : Translate("Ui.SomeStructuresWereNotLoaded") + catalogLoadErrors;
        changing = false;
        Closed += (_, _) => { findDelay.Stop(); searchDelay?.Cancel(); searchDelay?.Dispose(); };
        Closing += ClosingWindow;
        KeyDown += WindowKeyDown;
        AddHandler(KeyDownEvent, SaveKeyDown, RoutingStrategies.Tunnel);
        if (OperatingSystem.IsMacOS())
        {
            FindReplaceAction.InputGesture = new KeyGesture(Key.H, KeyModifiers.Meta | KeyModifiers.Shift);
            SaveMenu.InputGesture = new KeyGesture(Key.S, KeyModifiers.Meta);
            SaveAsMenu.InputGesture = new KeyGesture(Key.S, KeyModifiers.Meta | KeyModifiers.Shift);
        }
        Records.AddHandler(PointerPressedEvent, DragEntryPressed, RoutingStrategies.Tunnel);
        Records.AddHandler(PointerMovedEvent, DragEntryMoved, RoutingStrategies.Tunnel);
        Records.AddHandler(PointerReleasedEvent, DragEntryReleased, RoutingStrategies.Tunnel);
    }

    private Task<bool> RunAsync(string operation, Func<Task> action) => RunAsync(operation, action, [Workspace, Profiles]);

    private async Task<bool> RunAsync(string operation, Func<Task> action, IReadOnlyList<Control> controls)
    {
        if (busy) return false;
        busy = true;
        foreach (var control in controls) control.IsEnabled = false;
        Status.Text = "";
        try { await action(); return true; }
        catch (Exception error) { Status.Text = Translate("Ui.Failed", operation, error.Message); return false; }
        finally
        {
            foreach (var control in controls) control.IsEnabled = true;
            busy = false; UpdateControls(); UpdateTitle();
        }
    }

    public Task<bool> OpenPathAsync(string path) => RunAsync(Translate("Ui.OpenFile"), async () =>
    {
        ApplyFields();
        var fullPath = Path.GetFullPath(path);
        var existing = sessions.FirstOrDefault(session => string.Equals(session.SourcePath, fullPath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        if (existing is not null) { ActivateSession(existing); return; }
        var opened = await Task.Run(() => DocumentFiles.Read(path, catalog));
        var session = new EditorSession(catalogRoot, catalog, catalogName) { Document = opened, SourcePath = fullPath };
        sessions.Add(session); ActivateSession(session);
    });

    private async void OpenClicked(object? sender, RoutedEventArgs args) => await PickFilesAsync();

    private static bool IsSupportedDrop(IStorageItem item) => item is IStorageFile
        && item.TryGetLocalPath() is not null
        && DocumentFiles.IsDocumentPath(item.Name);

    private void FileDragOver(object? sender, DragEventArgs args)
    {
        args.DragEffects = !busy && args.DataTransfer.Contains(DataFormat.File)
            ? DragDropEffects.Copy : DragDropEffects.None;
        args.Handled = true;
    }

    private async void FileDrop(object? sender, DragEventArgs args)
    {
        args.Handled = true;
        if (busy) return;
        var files = args.DataTransfer.TryGetFiles()?.Where(IsSupportedDrop).Select(item => item.TryGetLocalPath()!).ToArray() ?? [];
        if (files.Length == 0) { Status.Text = Translate("Ui.DropLocalBINOrCFGFilesLua"); return; }
        foreach (string path in files)
            if (!await OpenPathAsync(path)) break;
    }

    private async Task PickFilesAsync()
    {
        if (busy) return;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Translate("Ui.OpenBINOrCFG"), AllowMultiple = true,
                FileTypeFilter = [DocumentFileType, AllFiles]
            });
            foreach (var file in files)
                if (file.TryGetLocalPath() is string path) await OpenPathAsync(path);
                else Status.Text = Translate("Ui.ChooseALocalFileSoItCan");
        }
        catch (Exception error) { Status.Text = Translate("Ui.OpenFailed") + error.Message; }
    }

    private void SetProfiles()
    {
        changing = true;
        Profiles.ItemsSource = structureChoices;
        Profiles.SelectedItem = structureChoices.FirstOrDefault(choice => ReferenceEquals(choice.Catalog, catalog));
        changing = false;
    }

    private async void StructureClicked(object? sender, RoutedEventArgs args)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Translate("Ui.ImportStructure"), AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType(Translate("Ui.StructureCatalogs")) { Patterns = ["*.cfg"] }]
        });
        if (files.Count == 0) return;
        await RunAsync(Translate("Ui.ImportStructure"), async () =>
        {
            ApplyFields();
            foreach (var selectedFile in files)
            {
                using var stream = await selectedFile.OpenReadAsync(); using var reader = new StreamReader(stream, Encoding.UTF8, true);
                string text = await reader.ReadToEndAsync(); _ = StructureCatalog.Parse(text);
                string name = Path.GetFileNameWithoutExtension(selectedFile.Name), target = Path.Combine(dataDirectory, name + ".cfg");
                for (int number = 2; File.Exists(target); number++) target = Path.Combine(dataDirectory, name + "-" + number.ToString(CultureInfo.InvariantCulture) + ".cfg");
                AtomicWrite(target, Encoding.UTF8.GetBytes(text)); RegisterStructure(target);
            }
            SetProfiles();
        });
    }

    private async void ProfileChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (changing || Profiles.SelectedItem is not StructureChoice choice || ReferenceEquals(choice.Catalog, catalog)) return;
        await RunAsync(Translate("Ui.SelectStructure"), async () =>
        {
            try
            {
                ApplyFields();
                var selected = choice.Catalog;
                CfgDocument? relabeled = document is null ? null : await Task.Run(() => CfgTextCodec.Read(CfgTextCodec.Write(document), selected));
                _ = relabeled?.GetRecordTree();
                catalogRoot = choice.File.Root; catalog = selected; catalogName = Path.GetFileName(choice.File.Path);
                active.AuthoredChildren.Clear();
                ClearHistoryForCatalogChange(active);
                document = relabeled; RebuildRecords();
            }
            finally { SetProfiles(); }
        });
    }

    private void RebuildRecords()
    {
        changing = true; current = null; editors.Clear(); Records.ItemsSource = null;
        allRecords = [];
        if (document is not null)
        {
            if (document.Format == BinaryFormat.T2b)
                allRecords.AddRange(document.Rows.Select((row, i) => new RecordChoice(i, row, null, i)));
            else
                foreach (var list in document.Lists)
                    for (int i = 0; i < list.Rows.Count; i++) allRecords.Add(new RecordChoice(allRecords.Count, list.Rows[i], list.Name, i));
        }
        changing = false;
        matching = allRecords.Where(item => Matches(item, Search.Text ?? "")).ToList();
        branches = [];
        if (document is not null)
        {
            var byRow = allRecords.ToDictionary(item => item.Row);
            var occurrences = new Dictionary<(RecordBranch? Parent, string Name), int>();
            var pending = new Stack<(CfgRecordNode Node, RecordBranch? Parent)>();
            foreach (var node in document.GetRecordTree().Reverse()) pending.Push((node, null));
            while (pending.TryPop(out var next))
            {
                var row = next.Node.Row;
                string? blockEnd = row is not null && document.Format == BinaryFormat.T2b ? document.GetBlockEnd(row.Name) : null;
                bool closing = row is not null && next.Parent?.Record is { } parent && document.Format == BinaryFormat.T2b
                    && document.GetBlockEnd(parent.Row.Name) == row.Name;
                var key = (next.Parent, row?.Name ?? next.Node.ListName ?? "");
                int occurrence = occurrences.GetValueOrDefault(key);
                if (!closing) occurrences[key] = occurrence + 1;
                var branch = new RecordBranch(next.Node, row is null ? null : byRow[row], next.Parent, blockEnd, closing, occurrence);
                branches.Add(branch);
                foreach (var child in next.Node.Children.Reverse()) pending.Push((child, branch));
            }
        }
        IncludeMatches(!string.IsNullOrEmpty(Search.Text)); ShowPage();
        UpdateControls();
        QueueFindResults();
    }

    private Task<bool> FindRecordsAsync(CancellationToken token) => RunAsync(Translate("Ui.Search"), () => FilterAsync(token),
        [MainMenu, FileActions, Tabs, Records, FieldPanel, RootAdd, Profiles]);

    private async Task FilterAsync(CancellationToken token)
    {
        ApplyFields();
        var scroll = Records.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        var offset = scroll?.Offset ?? default;
        var selection = Records.SelectedItems?.OfType<RecordBranch>().ToArray() ?? [];
        string text = Search.Text ?? "";
        active.Search = Search.Text ?? "";
        var results = await Task.Run(() => allRecords.Where(item => Matches(item, text)).ToList());
        if (token.IsCancellationRequested) return;
        matching = results;
        IncludeMatches(text.Length > 0); ShowPage();
        var shown = visibleBranches;
        if (scroll is not null)
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(Records.ItemsSource, shown))
                    scroll.Offset = selection.Any(shown.Contains) ? offset : default;
            }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void IncludeMatches(bool filtering)
    {
        var matches = matching.ToHashSet();
        foreach (var branch in branches) branch.SetSearch(Search.Text ?? "", branch.Record is not null && matches.Contains(branch.Record));
        includedBranches = filtering ? branches.Where(branch => branch.Record is not null && matches.Contains(branch.Record)).ToHashSet() : branches.ToHashSet();
        for (int i = branches.Count - 1; i >= 0; i--)
        {
            var branch = branches[i];
            if (includedBranches.Contains(branch) && branch.Parent is not null)
            {
                includedBranches.Add(branch.Parent);
                if (filtering) branch.Parent.IsExpanded = true;
            }
        }
    }

    private void RefreshVisibleBranches()
    {
        var shown = new HashSet<RecordBranch>();
        visibleBranches = [];
        foreach (var branch in branches)
            if (includedBranches.Contains(branch) && (branch.Parent is null || shown.Contains(branch.Parent) && branch.Parent.IsExpanded))
            { shown.Add(branch); if (!branch.IsClosing) visibleBranches.Add(branch); }
    }

    private void ShowPage()
    {
        var primary = Records.SelectedItem as RecordBranch;
        var selection = Records.SelectedItems?.OfType<RecordBranch>().ToArray() ?? [];
        changing = true; current = null; editors.Clear();
        RefreshVisibleBranches();
        Records.ItemsSource = visibleBranches;
        Records.SelectedItems?.Clear();
        if (primary is not null && visibleBranches.Contains(primary)) Records.SelectedItems?.Add(primary);
        foreach (var branch in selection.Where(visibleBranches.Contains))
            if (Records.SelectedItems?.Contains(branch) != true) Records.SelectedItems?.Add(branch);
        if (Records.SelectedItems?.Count == 0 && visibleBranches.Count > 0) Records.SelectedIndex = 0;
        changing = false;
        current = (Records.SelectedItem as RecordBranch)?.Record;
        BuildFields();
        UpdateControls();
    }

    private void FocusBranch(RecordBranch branch)
    {
        if (branch.IsClosing && branch.Parent is { } owner) branch = owner;
        for (var parent = branch.Parent; parent is not null; parent = parent.Parent) parent.IsExpanded = true;
        ShowPage(); Records.SelectedItem = branch; Records.ScrollIntoView(branch);
    }

    private void ToggleBranch(RecordBranch branch)
    {
        ApplyFields(); branch.IsExpanded = !branch.IsExpanded;
        FocusBranch(branch);
    }

    private async void ToggleClicked(object? sender, RoutedEventArgs args)
    {
        args.Handled = true;
        if (sender is Button { DataContext: RecordBranch branch })
            await RunAsync(Translate("Ui.ToggleRecords"), () => { ToggleBranch(branch); return Task.CompletedTask; });
    }

    private async void TreeKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.F2 && args.Source is not TextBox)
        {
            args.Handled = true;
            BeginRecordRename();
            return;
        }
        if (args.Key == Key.Delete || args.Key == Key.Back && args.KeyModifiers.HasFlag(KeyModifiers.Meta))
        {
            args.Handled = true;
            if (CanRemoveSelectedRecords()) await RunAsync(Translate("Ui.RemoveEntries"), RemoveSelectedRecordsAsync);
            return;
        }
        if (Records.SelectedItem is not RecordBranch branch || args.Key is not (Key.Left or Key.Right)) return;
        args.Handled = true;
        await RunAsync(Translate("Ui.NavigateRecords"), () =>
        {
            ApplyFields();
            if (args.Key == Key.Right)
            {
                if (branch.HasChildren && !branch.IsExpanded) ToggleBranch(branch);
                else if (branches.FirstOrDefault(child => child.Parent == branch && !child.IsClosing && includedBranches.Contains(child)) is { } child) FocusBranch(child);
            }
            else if (branch.HasChildren && branch.IsExpanded) ToggleBranch(branch);
            else if (branch.Parent is not null) FocusBranch(branch.Parent);
            return Task.CompletedTask;
        });
    }

    private void RecordChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (changing) return;
        try
        {
            ApplyFields(); current = (Records.SelectedItem as RecordBranch)?.Record; BuildFields();
        }
        catch (Exception error)
        {
            changing = true; Records.SelectedItem = branches.FirstOrDefault(branch => branch.Record == current); changing = false;
            Status.Text = Translate("Ui.EditNotApplied") + error.Message;
        }
    }

    private void BuildFields()
    {
        editors.Clear();
        if (current is null || document is null) { UpdateControls(); RefreshTextPreview(); return; }
        var row = current.Row;
        var definitions = catalog.GetFields(document.Format, row.Name, row.Values.Count);
        var types = document.Types;
        IReadOnlyList<CfgField> native = current.ListName is null ? [] : document.GetListFields(current.ListName);
        for (int i = 0; i < row.Values.Count; i++)
        {
            string name = active.UseTags && document.Format == BinaryFormat.T2b && definitions.Count == row.Values.Count ? definitions[i].Name : row.FieldNames[i];
            if (active.UseTags && document.Format == BinaryFormat.Rdbnp && definitions.SingleOrDefault(field => field.Name == name)?.Alias is string alias)
                name = alias + " (" + name + ")";
            CfgField? descriptor = i < native.Count ? native[i] : null;
            Add(row.Values[i], i, [], name, descriptor, 0);
        }
        foreach (var field in editors) field.SearchQuery = Search.Text ?? "";
        UpdateControls();
        RefreshTextPreview();

        string DisplayLabel(int root, int[] path, string fallback) => active.UseTags ? catalog.GetFieldLabel(document.Format, row.Name, row.Values.Count, string.Join(".", new[] { root }.Concat(path))) ?? fallback : fallback;

        void Add(CfgValue value, int rootIndex, int[] path, string label, CfgField? descriptor, int componentWidth)
        {
            if (value.Kind is ValueKind.Array or ValueKind.Structure or ValueKind.Vector)
            {
                if (value.Items.Count == 0)
                    editors.Add(new FieldEdit(rootIndex, path, value, 0, DisplayLabel(rootIndex, path, label), false, false, active.UseTags, FieldChanged));
                CfgType? structure = value.Kind == ValueKind.Structure && descriptor is not null && descriptor.TypeCode < types.Count ? types[descriptor.TypeCode] : null;
                for (int i = 0; i < value.Items.Count; i++)
                {
                    CfgField? child = structure is not null && i < structure.Fields.Count ? structure.Fields[i] : value.Kind == ValueKind.Array ? descriptor : null;
                    string suffix = structure is not null ? "." + structure.Fields[i].Name : $"[{i}]";
                    Add(value.Items[i], rootIndex, [.. path, i], label + suffix, child, value.Kind == ValueKind.Vector ? 4 : 0);
                }
                return;
            }
            int width = document.T2bValueWidth ?? descriptor?.PrimitiveSize ?? componentWidth;
            editors.Add(new FieldEdit(rootIndex, path, value, width, DisplayLabel(rootIndex, path, label), path.Length == 0 && CanRemoveValue(rootIndex), active.IsAuthoring && document.Format == BinaryFormat.T2b && path.Length == 0, active.UseTags, FieldChanged));
        }
    }

    private void ApplyFields()
    {
        if (current is null || !editors.Any(field => field.IsChanged || field.IsLabelChanged)) return;
        var changes = new Dictionary<int, CfgValue>();
        foreach (var field in editors.Where(field => field.IsChanged))
        {
            CfgValue parsed;
            try { parsed = field.Parse(); }
            catch (Exception error) when (error is FormatException or OverflowException or ArgumentException)
            { throw new FormatException($"{field.Label}: {error.Message}", error); }
            CfgValue root = changes.GetValueOrDefault(field.RootIndex, current.Row.Values[field.RootIndex]);
            changes[field.RootIndex] = ValueText.Replace(root, field.Path, 0, parsed);
        }
        var checkpoint = changes.Count > 0 ? CaptureSnapshot() : null;
        if (checkpoint is not null)
        {
            var preview = CfgTextCodec.Read(checkpoint.Text, catalog);
            var row = current.ListName is null ? preview.Rows[current.ListIndex] : preview.GetList(current.ListName).Rows[current.ListIndex];
            Assign(preview, row);
        }
        ApplyLabels();
        Assign(document!, current.Row);
        if (checkpoint is not null) { active.History.Record(checkpoint); MarkDirty(); QueueFindResults(); }
        BuildFields();

        void Assign(CfgDocument target, CfgRow row)
        {
            foreach (var change in changes)
                if (target.Format == BinaryFormat.T2b) target.SetT2bValue(row, change.Key, change.Value);
                else row.SetValue(change.Key, change.Value);
        }
    }

    private void MarkDirty() { dirty = true; UpdateTitle(); }
    private void UpdateTitle()
    {
        active.Title = (HasChanges ? "* " : "") + (sourcePath.Length == 0 ? active.UnsavedName : Path.GetFileName(sourcePath));
        Title = document is null ? "Sienna Editor" : active.Title + " - Sienna Editor";
    }

    private async Task SaveAsAsync()
    {
        if (document is null) { Status.Text = Translate("Ui.OpenAFileBeforeSaving"); return; }
        ApplyFields();
        var target = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Translate("Ui.SaveReconstructedBIN"), ShowOverwritePrompt = true,
            SuggestedFileName = sourcePath.Length == 0 ? active.UnsavedName + ".cfg.bin" : Path.GetFileNameWithoutExtension(sourcePath) + ".edited.bin",
            FileTypeChoices = [new FilePickerFileType(Translate("Ui.BINFile")) { Patterns = ["*.bin"] }]
        });
        if (target is null) return;
        string path = target.TryGetLocalPath() ?? throw new IOException(Translate("Ui.ChooseALocalDestinationForAtomicSaving"));
        await WriteDocumentAsync(path, false, true);
    }

    internal static void AtomicWrite(string path, byte[] bytes)
    {
        string temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, ".sienna-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { stream.Write(bytes); stream.Flush(true); }
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private async Task DuplicateRecordAsync()
    {
        if (document is null || current is null) throw new InvalidOperationException(Translate("Ui.SelectARecordFirst"));
        ApplyFields(); var selected = SelectedRecords();
        if (selected.Count == 0) return;
        await EditDocumentAsync(copy => DuplicateRecords(copy, selected), selected[^1].Ordinal + 1);
    }

    private static void DuplicateRecords(CfgDocument copy, IReadOnlyList<RecordChoice> selected)
    {
        int insertion = selected[^1].ListIndex + 1;
        if (selected[0].ListName is { } listName)
        {
            var clones = selected.Select(item => copy.GetList(listName).Rows[item.ListIndex].Clone()).ToArray();
            foreach (var row in clones) copy.InsertListRow(listName, insertion++, row);
        }
        else
        {
            var clones = selected.Select(item => copy.Rows[item.ListIndex].Clone()).ToArray();
            foreach (var row in clones) copy.InsertRow(insertion++, row);
        }
    }

    private async Task<bool> AskAsync(string title, string message, string accept)
        => await AskAsync(this, title, message, accept);

    private async Task<bool> AskAsync(Window owner, string title, string message, string accept, string? cancel = null)
    {
        var dialog = new Window { Title = title, Width = 470, SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var yes = new Button { Content = accept };
        var no = new Button { Content = cancel ?? Translate("Ui.KeepEditing") };
        yes.Click += (_, _) => dialog.Close(true); no.Click += (_, _) => dialog.Close(false);
        dialog.Content = new StackPanel { Margin = new Thickness(16), Spacing = 12, Children = { new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap }, new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 12, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Children = { no, yes } } } };
        return await dialog.ShowDialog<bool>(owner);
    }

    private async void ClosingWindow(object? sender, WindowClosingEventArgs args)
    {
        if (allowClose) return;
        if (busy) { args.Cancel = true; Status.Text = Translate("Ui.WaitForTheCurrentOperationToFinish"); return; }
        try { ApplyLabels(); }
        catch (Exception error) { args.Cancel = true; Status.Text = Translate("Ui.CannotClose") + error.Message; return; }
        int modified = sessions.Count(session => ReferenceEquals(session, active) ? HasChanges : session.Dirty);
        if (modified == 0) return;
        args.Cancel = true;
        if (await AskAsync(Translate("Ui.UnsavedChanges"), Translate("Ui.CloseSiennaEditorAndDiscardChangesIn", modified), Translate("Ui.DiscardAndClose"))) { allowClose = true; Close(); }
    }

    private async void WindowKeyDown(object? sender, KeyEventArgs args)
    {
        if (busy || (args.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0) return;
        if (args.Key == Key.F) { args.Handled = true; Search.Focus(); Search.SelectAll(); }
        else if (args.Key == Key.H && (OperatingSystem.IsMacOS()
            ? args.KeyModifiers == (KeyModifiers.Meta | KeyModifiers.Shift)
            : args.KeyModifiers == KeyModifiers.Control))
        { args.Handled = true; FindReplaceClicked(this, new RoutedEventArgs()); }
        else if (args.Key == Key.Z && args.KeyModifiers.HasFlag(KeyModifiers.Shift) || args.Key == Key.Y)
        { args.Handled = true; await RunAsync(Translate("Ui.Redo"), RedoAsync); }
        else if (args.Key == Key.Z) { args.Handled = true; await RunAsync(Translate("Ui.Undo"), UndoAsync); }
        else if (args.Key == Key.E && args.KeyModifiers.HasFlag(KeyModifiers.Shift)) { args.Handled = true; ExportBatchClicked(this, new RoutedEventArgs()); }
        else if (args.Key == Key.N) { args.Handled = true; await NewDocumentAsync(); }
        else if (args.Key == Key.O) { args.Handled = true; await PickFilesAsync(); }
        else if (args.Key == Key.W) { args.Handled = true; await CloseSessionAsync(active); }
    }

    private async void SaveKeyDown(object? sender, KeyEventArgs args)
    {
        if (busy) return;
        var primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (args.KeyModifiers == KeyModifiers.Alt && (args.Key == Key.S || args.PhysicalKey == PhysicalKey.S))
        {
            args.Handled = true;
            await RunAsync(Translate("Ui.SaveAll77"), SaveAllAsync);
        }
        else if (args.Key == Key.S && args.KeyModifiers == (primary | KeyModifiers.Shift))
        {
            args.Handled = true;
            await RunAsync(Translate("Ui.SaveAs"), SaveAsAsync);
        }
        else if (args.Key == Key.S && args.KeyModifiers == primary)
        {
            args.Handled = true;
            await RunAsync(Translate("Ui.Save"), async () => { await SaveCurrentAsync(); });
        }
    }

    private async void SearchKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape)
        {
            args.Handled = true; Search.Text = ""; await SearchAsync(TimeSpan.Zero); return;
        }
        if (args.Key != Key.Enter) return;
        args.Handled = true;
        await SearchAsync(TimeSpan.Zero);
    }
    private async void SaveBinClicked(object? sender, RoutedEventArgs args) => await RunAsync(Translate("Ui.SaveBIN"), SaveAsAsync);
    private async void DuplicateClicked(object? sender, RoutedEventArgs args) => await RunAsync(Translate("Ui.DuplicateRecord"), DuplicateRecordAsync);
    private async void DeleteClicked(object? sender, RoutedEventArgs args) => await RunAsync(Translate("Ui.RemoveEntries"), RemoveSelectedRecordsAsync);
}
