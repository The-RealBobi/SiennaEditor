using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using CFGBINManager;

namespace SiennaEditor;

public sealed partial class EditorWindow
{
    private CancellationTokenSource? searchDelay;
    private static bool Matches(RecordChoice item, string text) => (text.Length == 0 || item.Row.Name.Contains(text, StringComparison.Ordinal) || item.Row.Values.Any(value => ValueText.Contains(value, text)));

    private async void SearchChanged(object? sender, TextChangedEventArgs args)
    {
        if (changing || (Search.Text ?? "") == active.Search) return;
        active.Search = Search.Text ?? "";
        await SearchAsync(TimeSpan.FromMilliseconds(180));
    }

    private async Task SearchAsync(TimeSpan delay)
    {
        searchDelay?.Cancel(); searchDelay?.Dispose();
        searchDelay = new CancellationTokenSource();
        var token = searchDelay.Token;
        try
        {
            await Task.Delay(delay, token);
            while (busy) await Task.Delay(25, token);
            if (!token.IsCancellationRequested) await FindRecordsAsync(token);
        }
        catch (OperationCanceledException) { }
    }
    private void FieldChanged() { UpdateTitle(); UpdateControls(); RefreshTextPreview(); }
    private void NullFieldClicked(object? sender, RoutedEventArgs args)
    {
        if (sender is MenuItem { DataContext: FieldEdit field } && field.IsString) field.IsNull = !field.IsNull;
    }
    private void RestoreFieldClicked(object? sender, RoutedEventArgs args)
    {
        if (sender is MenuItem { DataContext: FieldEdit field }) field.Reset();
    }

    private void RecordPointerPressed(object? sender, PointerPressedEventArgs args)
    {
        if (!args.GetCurrentPoint(Records).Properties.IsRightButtonPressed || args.Source is not Visual source) return;
        var item = source.GetVisualAncestors().OfType<ListBoxItem>().FirstOrDefault();
        if (item?.DataContext is not RecordBranch branch) return;
        try { ApplyFields(); if (Records.SelectedItems?.Contains(branch) != true) Records.SelectedItem = branch; }
        catch (Exception error) { args.Handled = true; Status.Text = Translate("Ui.EditNotApplied") + error.Message; }
    }

    private void FocusOrdinal(int ordinal)
    {
        if (branches.FirstOrDefault(branch => branch.Record?.Ordinal == ordinal) is { } branch) FocusBranch(branch);
    }

    private List<RecordChoice> SelectedRecords()
    {
        if (Records.SelectedItem is not RecordBranch selected) return [];
        int index = branches.IndexOf(selected);
        return branches.Skip(index).TakeWhile((branch, offset) => offset == 0 || branch.Depth > selected.Depth)
            .Where(branch => branch.Record is not null).Select(branch => branch.Record!).ToList();
    }

    private List<RecordChoice> SelectedRowsToRemove()
    {
        var selection = (Records.SelectedItems?.OfType<RecordBranch>() ?? []).ToHashSet();
        var selected = new List<RecordChoice>();
        int selectedDepth = int.MaxValue;
        foreach (var branch in branches)
        {
            if (branch.Depth <= selectedDepth) selectedDepth = int.MaxValue;
            if (selection.Contains(branch)) selectedDepth = Math.Min(selectedDepth, branch.Depth);
            if (selectedDepth != int.MaxValue && branch.Record is not null) selected.Add(branch.Record);
        }
        return selected;
    }

    private static void RemoveRecords(CfgDocument copy, IReadOnlyList<RecordChoice> selected) =>
        copy.RemoveRows(selected.Select(item => item.ListName is null ? copy.Rows[item.ListIndex] : copy.GetList(item.ListName).Rows[item.ListIndex]).ToArray());

    private async Task RemoveSelectedRecordsAsync()
    {
        if (document is null) throw new InvalidOperationException(Translate("Ui.OpenAFileFirst"));
        ApplyFields();
        var selected = SelectedRowsToRemove();
        if (selected.Count == 0) return;
        if (!await AskAsync(Translate("Ui.RemoveEntries"), Translate("Ui.RemoveEntriesIncludingContainedChildren", selected.Count), Translate("Ui.Remove"))) return;
        await EditDocumentAsync(copy => RemoveRecords(copy, selected), selected[0].Ordinal);
    }

    private async Task EditDocumentAsync(Action<CfgDocument> edit, int focusOrdinal)
    {
        if (document is null) throw new InvalidOperationException(Translate("Ui.OpenAFileFirst"));
        ApplyFields();
        var checkpoint = CaptureSnapshot();
        CfgDocument rebuilt = await Task.Run(() =>
        {
            var copy = CfgTextCodec.Read(CfgTextCodec.Write(document), catalog);
            edit(copy);
            byte[] bytes = BinCodec.Write(copy);
            var result = copy.T2bValueWidth is int width ? BinCodec.Read(bytes, catalog, width) : BinCodec.Read(bytes, catalog);
            _ = result.GetRecordTree();
            return result;
        });
        active.History.Record(checkpoint);
        document = rebuilt; MarkDirty(); RebuildRecords();
        FocusOrdinal(Math.Min(focusOrdinal, allRecords.Count - 1));
    }

    private async Task<string?> AskNameAsync(string initial)
    {
        var dialog = new Window { Title = Translate("Ui.AddEntry"), Width = 480, SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var name = new TextBox { Text = initial };
        var add = new Button { Content = Translate("Ui.Add") }; var cancel = new Button { Content = Translate("Ui.Cancel") };
        add.Click += (_, _) => { if (!string.IsNullOrWhiteSpace(name.Text)) dialog.Close(name.Text.Trim()); };
        cancel.Click += (_, _) => dialog.Close();
        dialog.Content = new StackPanel { Margin = new Thickness(16), Spacing = 12, Children =
        { new TextBlock { Text = Translate("Ui.RecordName") }, name, new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, Children = { add, cancel } } } };
        return await dialog.ShowDialog<string?>(this);
    }

    private enum EntryPlacement { Root, Sibling, Child }

    private async Task AddRecordAsync(EntryPlacement placement)
    {
        if (document is null) throw new InvalidOperationException(Translate("Ui.OpenOrCreateAFileBeforeAdding"));
        ApplyFields();
        var branch = placement == EntryPlacement.Root ? null : Records.SelectedItem as RecordBranch;
        bool child = placement == EntryPlacement.Child;
        if (child && branch is null) throw new InvalidOperationException(Translate("Ui.SelectTheParentEntryOrListFirst"));
        if (document.Format == BinaryFormat.Rdbnp)
        {
            string listName = branch?.ListName ?? throw new InvalidOperationException(Translate("Ui.SelectAListOrEntryFirst"));
            if (child && branch!.Record is not null) throw new InvalidOperationException(Translate("Ui.ThisEntryHasNoNativeChildRecords"));
            if (!child && branch!.Record is null) throw new InvalidOperationException(Translate("Ui.SelectAnEntryToAddASibling"));
            var list = document.GetList(listName);
            CfgRow template = branch.Record?.Row ?? list.Rows.FirstOrDefault() ?? throw new InvalidOperationException(Translate("Ui.ThisEmptyNativeListHasNoEntry"));
            int index = child ? list.Rows.Count : branch.Record!.ListIndex + 1;
            int ordinal = allRecords.TakeWhile(item => item.ListName != listName).Count() + index;
            await EditDocumentAsync(copy => InsertNativeEntry(copy, listName, index, template), ordinal);
            return;
        }

        var parent = child ? branch : branch?.Parent;
        string? parentName = parent?.Record?.Row.Name;
        var childNames = parentName is null ? [] : ChildEntryNames(parentName).ToArray();
        if (child && childNames.Length == 0) throw new InvalidOperationException(Translate("Ui.TheStructureDefinesNoChildRelationshipFor"));
        bool closing = branch?.Record is { } selected && IsClosingEntry(selected.Row.Name);
        string initial = child || closing ? childNames.FirstOrDefault() ?? "NEW_ENTRY" : branch?.Record?.Row.Name ?? "NEW_ENTRY";
        string? name = await AskNameAsync(initial);
        if (name is null) {  return; }
        name = catalog.ResolveEntry(BinaryFormat.T2b, name);
        int insertion = child ? branch!.Record!.Ordinal + 1 : closing ? branch!.Record!.Ordinal
            : placement == EntryPlacement.Root ? RootInsertion() : SelectedRecords().LastOrDefault()?.Ordinal + 1 ?? document.Rows.Count;
        int parentOrdinal = parent?.Record?.Ordinal ?? -1;
        await EditDocumentAsync(copy =>
        {
            var before = RowParents(copy);
            CfgRow? expectedParent = parentOrdinal < 0 ? null : copy.Rows[parentOrdinal];
            CfgRow Create(string tag)
            {
                var template = copy.Rows.FirstOrDefault(row => row.Name == tag);
                var values = template?.Values.Select(EmptyValue).ToArray();
                if (values is null && catalog.Counts.Any(rule => rule.Start == tag && rule.Position == 0)) values = [CfgValue.Signed(0)];
                return copy.CreateT2bRow(tag, values ?? []);
            }
            var added = Create(name);
            copy.InsertRow(insertion, added);
            string? end = copy.GetBlockEnd(name);
            if (!string.IsNullOrEmpty(end)) copy.InsertRow(insertion + 1, Create(end));
            var after = RowParents(copy);
            if (!after.TryGetValue(added, out var actualParent) || !ReferenceEquals(actualParent, expectedParent))
                throw new InvalidOperationException(Translate("Ui.TheStructureCannotPlaceThisEntryAt"));
            if (before.Any(item => !after.TryGetValue(item.Key, out var newParent) || !ReferenceEquals(item.Value, newParent)))
                throw new InvalidOperationException(Translate("Ui.AddingThisEntryWouldChangeTheParent"));
        }, insertion);
    }

    private static Dictionary<CfgRow, CfgRow?> RowParents(CfgDocument source)
    {
        var parents = new Dictionary<CfgRow, CfgRow?>();
        var pending = new Stack<(CfgRecordNode Node, CfgRow? Parent)>();
        foreach (var root in source.GetRecordTree()) pending.Push((root, null));
        while (pending.TryPop(out var item))
        {
            if (item.Node.Row is { } row) parents.Add(row, item.Parent);
            foreach (var nested in item.Node.Children) pending.Push((nested, item.Node.Row));
        }
        return parents;
    }

    private async void AddContextPressed(object? sender, PointerPressedEventArgs args)
    {
        if (sender is not MenuItem menu || !args.GetCurrentPoint(menu).Properties.IsLeftButtonPressed || args.Source is not Visual source) return;
        if (source.GetVisualAncestors().Prepend(source).OfType<MenuItem>().FirstOrDefault() != menu) return;
        if (!canAddSibling) return;
        args.Handled = true; Records.ContextMenu?.Close();
        await RunAsync(Translate("Ui.AddEntry"), () => AddRecordAsync(EntryPlacement.Sibling));
    }

    private async void AddContextKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key is not (Key.Enter or Key.Space) || !ReferenceEquals(args.Source, sender)) return;
        if (!canAddSibling) return;
        args.Handled = true; Records.ContextMenu?.Close();
        await RunAsync(Translate("Ui.AddEntry"), () => AddRecordAsync(EntryPlacement.Sibling));
    }

    private IEnumerable<string> ChildEntryNames(string name) =>
        catalog.Counts.Where(rule => rule.Start == name).Select(rule => rule.Child)
            .Concat(catalog.Children.Where(rule => rule.Parent == name).Select(rule => rule.Child)).Distinct(StringComparer.Ordinal);

    private static void InsertNativeEntry(CfgDocument copy, string list, int index, CfgRow template)
    {
        var row = template.Clone();
        for (int i = 0; i < row.Values.Count; i++) row.SetValue(i, EmptyValue(row.Values[i]));
        copy.InsertListRow(list, index, row);
    }

    private static CfgValue EmptyValue(CfgValue value) => value.Kind switch
    {
        ValueKind.String => CfgValue.String(""),
        ValueKind.Array => value with { Items = value.Items.Select(EmptyValue).ToArray() },
        ValueKind.Structure or ValueKind.Vector => value with { Items = value.Items.Select(EmptyValue).ToArray() },
        _ => value with { Bits = 0 }
    };
    private bool IsClosingEntry(string name) => catalog.Counts.Any(rule => rule.End.Length > 0 && rule.End == name)
        || document!.Rows.Any(row => document.GetBlockEnd(row.Name) == name);
    private bool IsBlockEntry(string name) => document!.GetBlockEnd(name) is not null;

    private int RootInsertion()
    {
        var last = document!.GetRecordTree().LastOrDefault();
        return last?.Row is { } row && catalog.Counts.Any(rule => rule.Start == row.Name && rule.End.Length == 0) ? last.RowIndex : document.Rows.Count;
    }
    private async void AddRootClicked(object? sender, RoutedEventArgs args) => await RunAsync(Translate("Ui.AddRootEntry"), () => AddRecordAsync(EntryPlacement.Root));
    private async void AddSiblingClicked(object? sender, RoutedEventArgs args)
    {
        args.Handled = true;
        await RunAsync(Translate("Ui.AddEntry"), () => AddRecordAsync(EntryPlacement.Sibling));
    }
    private async void AddChildClicked(object? sender, RoutedEventArgs args)
    {
        args.Handled = true;
        await RunAsync(Translate("Ui.AddChildEntry"), () => AddRecordAsync(EntryPlacement.Child));
    }
    private async void AddValueClicked(object? sender, RoutedEventArgs args) => await RunAsync(Translate("Ui.AddValue"), async () =>
    {
        if (current is null) throw new InvalidOperationException(Translate("Ui.SelectARecordFirst"));
        int ordinal = current.Ordinal, index = current.Row.Values.Count;
        await EditDocumentAsync(copy => copy.InsertT2bValue(copy.Rows[ordinal], index, CfgValue.Signed(0)), ordinal);
    });
    private async void RemoveValueClicked(object? sender, RoutedEventArgs args)
    {
        if (sender is not MenuItem { DataContext: FieldEdit field } || !field.CanRemove || current is null) return;
        int ordinal = current.Ordinal;
        await RunAsync(Translate("Ui.RemoveValue"), () => EditDocumentAsync(copy => copy.RemoveT2bValue(copy.Rows[ordinal], field.RootIndex), ordinal));
    }

}
