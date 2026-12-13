using System.ComponentModel;
using Avalonia;
using CFGBINManager;

namespace SiennaEditor;

internal sealed class RecordBranch : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private bool expanded;
    private bool renaming;
    public bool IsRenaming
    {
        get => renaming;
        set
        {
            if (renaming == value) return;
            renaming = value;
            PropertyChanged?.Invoke(this, new(nameof(IsRenaming)));
        }
    }
    public RecordChoice? Record { get; }
    public RecordBranch? Parent { get; }
    public bool HasChildren { get; }
    public bool IsClosing { get; }
    public int Depth { get; }
    public Thickness Indent => new(Depth * 16, 0, 0, 0);
    private readonly string? heading;
    public string Heading => heading ?? Translate("Ui.Records");
    private string search = "";
    private bool directMatch;
    public Avalonia.Controls.Documents.InlineCollection HeadingParts => SearchHighlight.Create(Heading, search);
    public double HeadingOpacity => search.Length > 0 && !directMatch ? 0.65 : 1;
    public string SearchDescription => search.Length > 0 ? directMatch ? Translate("Ui.MatchingEntry") + Heading : Translate("Ui.ContextParent") + Heading : Heading;
    public void SetSearch(string query, bool matches)
    {
        search = query; directMatch = matches;
        PropertyChanged?.Invoke(this, new(nameof(HeadingParts)));
        PropertyChanged?.Invoke(this, new(nameof(HeadingOpacity)));
        PropertyChanged?.Invoke(this, new(nameof(SearchDescription)));
    }
    public void UpdateLanguage()
    {
        PropertyChanged?.Invoke(this, new(nameof(Heading)));
        PropertyChanged?.Invoke(this, new(nameof(HeadingParts)));
        PropertyChanged?.Invoke(this, new(nameof(SearchDescription)));
        PropertyChanged?.Invoke(this, new(nameof(ToggleName)));
    }

    public string? ListName { get; }
    public string Key => Record is null ? "list:" + ListName : "row:" + Record.Ordinal;
    public string Toggle => expanded ? "▾" : "▸";
    public string ToggleName => (expanded ? Translate("Ui.Collapse") : Translate("Ui.Expand")) + Heading;
    public override string ToString() => Heading;
    public bool IsExpanded
    {
        get => expanded;
        set
        {
            if (expanded == value) return;
            expanded = value;
            PropertyChanged?.Invoke(this, new(nameof(Toggle)));
            PropertyChanged?.Invoke(this, new(nameof(ToggleName)));
        }
    }

    public RecordBranch(CfgRecordNode node, RecordChoice? record, RecordBranch? parent, string? blockEnd, bool isClosing, int occurrence)
    {
        ListName = node.ListName; Record = record; Parent = parent; Depth = parent is null ? 0 : parent.Depth + 1;
        IsClosing = isClosing;
        HasChildren = node.Children.Any(child => child.Row?.Name != blockEnd);
        heading = record?.Row.Name ?? node.ListName;
        if (record is not null && blockEnd is not null && blockEnd.EndsWith("_END", StringComparison.Ordinal))
        {
            string name = blockEnd[..^4];
            if (record.Row.Name == name + "_BGN" || record.Row.Name == name + "_BEG" || record.Row.Name == name + "_BEGIN" || record.Row.Name == name + "_START")
                heading = name;
        }
        if (record is not null) heading += $"_{occurrence}";
        expanded = parent is null;
    }
}
