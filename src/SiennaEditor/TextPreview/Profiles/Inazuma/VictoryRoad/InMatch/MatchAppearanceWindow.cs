using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SkiaSharp;

namespace SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad.InMatch;

internal sealed class MatchAppearanceWindow : Window
{
    private readonly Grid pages = new();
    private readonly Grid headers = new() { ColumnDefinitions = new("*,*,*"), ColumnSpacing = 4 };
    private readonly ToggleButton[] tabs = new ToggleButton[3];
    private readonly Control[] pagesByTab = new Control[3];
    private readonly List<VictoryRoadNames.CharacterChoice> people;
    private readonly TextBox search = new();
    private readonly ListBox characters = new() { MinHeight = 228, MaxHeight = 340 };
    private readonly ListBox outfits = new() { MinHeight = 228, MaxHeight = 340 };
    private readonly ComboBox versions = new();
    private readonly CheckBox keeper = new();
    private readonly CheckBox worn = new();
    private readonly CheckBox highQuality = new();
    private readonly TextBox packageCode = new();
    private readonly Button applyPackage = new();
    private readonly Button resetPackage = new();
    private readonly TextBlock packageError = new();
    private string? appliedPackage;
    private readonly StackPanel face = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
    private readonly StackPanel mouth = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
    private readonly StackPanel faceRow = new() { Spacing = 4 };
    private readonly StackPanel mouthRow = new() { Spacing = 4 };
    private readonly StackPanel textures = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
    private readonly StackPanel textureRow = new() { Spacing = 4 };
    private int[] textureIds = [];
    private Action<int>? selectTexture;
    private readonly TextBlock noExpressions = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Image portrait = new() { Width = 228, Height = 228, VerticalAlignment = VerticalAlignment.Center };
    private Bitmap? portraitBitmap;
    private uint? portraitId;
    private bool updating;
    private bool resizePending;
    private double lastWidth;

    internal MatchAppearanceWindow(IEnumerable<VictoryRoadNames.CharacterChoice> choices,
        Action<VictoryRoadNames.CharacterChoice> selectCharacter, Action<int> selectVersion,
        Action<int> selectKit, Action<bool> setKeeper, Action<bool> setWorn, Action<int> setFace, Action<int> setMouth, Action<int> setTexture, Action<bool> setQuality, Func<string?, Task<bool>> setPackage)
    {
        Width = 665;
        Height = 320;
        MinWidth = 665;
        MinHeight = 290;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        BindText(this, TitleProperty, "Ui.PreviewAppearance");
        BindText(search, TextBox.PlaceholderTextProperty, "Ui.SearchPreviewCharacter");
        BindText(search, AutomationProperties.NameProperty, "Ui.SearchPreviewCharacter");
        people = choices.OrderBy(choice => choice.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(choice => choice.Code, StringComparer.OrdinalIgnoreCase).ToList();
        characters.ItemsSource = people;
        characters.ItemTemplate = new FuncDataTemplate<VictoryRoadNames.CharacterChoice>((choice, _) =>
            new TextBlock { Text = choice?.Name }, supportsRecycling: false);
        search.TextChanged += (_, _) => FilterCharacters();
        characters.SelectionChanged += (_, _) =>
        {
            if (characters.SelectedItem is VictoryRoadNames.CharacterChoice choice) selectCharacter(choice);
        };
        BindText(highQuality, ContentControl.ContentProperty, "Ui.HighQualityModel");
        highQuality.IsVisible = false;
        highQuality.IsCheckedChanged += (_, _) => { if (!updating) setQuality(highQuality.IsChecked == true); };
        BindText(packageCode, TextBox.PlaceholderTextProperty, "Ui.FacePackage");
        BindText(packageCode, AutomationProperties.NameProperty, "Ui.FacePackage");
        BindText(applyPackage, ContentControl.ContentProperty, "Ui.Apply");
        BindText(resetPackage, ContentControl.ContentProperty, "Ui.DefaultFaceModel");
        BindText(packageError, TextBlock.TextProperty, "Ui.FacePackageNotFound");
        packageError.IsVisible = false;
        applyPackage.Click += async (_, _) =>
        {
            string code = packageCode.Text?.Trim() ?? "";
            if (code.Length == 0) return;
            applyPackage.IsEnabled = false;
            try
            {
                bool found = await setPackage(code);
                packageError.IsVisible = !found;
            }
            finally { applyPackage.IsEnabled = true; }
        };
        resetPackage.Click += async (_, _) =>
        {
            await setPackage(null);
            packageCode.Text = "";
            packageError.IsVisible = false;
        };
        var packageOptions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4,
            Children = { packageCode, applyPackage, resetPackage } };
        var packageControls = new StackPanel { Spacing = 4, Children = { packageOptions, packageError } };
        var characterPage = new Grid { RowDefinitions = new("Auto,*,Auto,Auto"), RowSpacing = 8,
            Children = { search, characters, highQuality, packageControls } };
        Grid.SetRow(packageControls, 3);
        Grid.SetRow(characters, 1);
        Grid.SetRow(highQuality, 2);

        BindText(versions, AutomationProperties.NameProperty, "Ui.PreviewCharacterVersion");
        BindText(keeper, ContentControl.ContentProperty, "Ui.KeeperUniform");
        BindText(worn, ContentControl.ContentProperty, "Ui.WornUniform");
        versions.SelectionChanged += (_, _) =>
        {
            if (!updating && versions.SelectedIndex >= 0) selectVersion(versions.SelectedIndex);
        };
        outfits.SelectionChanged += (_, _) =>
        {
            if (!updating && outfits.SelectedIndex >= 0) selectKit(outfits.SelectedIndex);
        };
        keeper.IsCheckedChanged += (_, _) => { if (!updating) setKeeper(keeper.IsChecked == true); };
        worn.IsCheckedChanged += (_, _) => { if (!updating) setWorn(worn.IsChecked == true); };
        var kitOptions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { keeper, worn } };
        var outfitPage = new Grid { RowDefinitions = new("Auto,*,Auto"), RowSpacing = 8, Children = { versions, outfits, kitOptions } };
        Grid.SetRow(outfits, 1);
        Grid.SetRow(kitOptions, 2);

        selectTexture = setTexture;
        var textureLabel = new TextBlock();
        BindText(textureLabel, TextBlock.TextProperty, "Ui.PreviewFaceTexture");
        textureRow.Children.Add(textureLabel);
        textureRow.Children.Add(new ScrollViewer { Content = textures, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
        AddExpressionControl(faceRow, face, "Ui.PreviewFace", setFace);
        AddExpressionControl(mouthRow, mouth, "Ui.PreviewMouth", setMouth);
        BindText(noExpressions, TextBlock.TextProperty, "Ui.PreviewNoExpressionAtlas");
        var expressionPage = new StackPanel { Spacing = 8, Children = { textureRow, faceRow, mouthRow, noExpressions } };
        AddTab(0, "Ui.Speaker", characterPage);
        AddTab(1, "Ui.PreviewClothes", outfitPage);
        AddTab(2, "Ui.PreviewFacialExpression", expressionPage);
        SelectPage(0);
        var tabContent = new Grid { RowDefinitions = new("Auto,Auto"), RowSpacing = 8, Children = { headers, pages } };
        Grid.SetRow(pages, 1);
        var layout = new Grid { Margin = new Thickness(12), ColumnDefinitions = new("*,Auto"), ColumnSpacing = 12, Children = { tabContent, portrait } };
        Grid.SetColumn(portrait, 1);
        Content = layout;
        Opened += (_, _) => ResizeToContent();
        SizeChanged += (_, _) =>
        {
            if (Math.Abs(Bounds.Width - lastWidth) < 1) return;
            lastWidth = Bounds.Width;
            ResizeToContent();
        };
        Closed += (_, _) => SetPortrait(null);
    }

    private void FilterCharacters() =>
        characters.ItemsSource = people.Where(choice => VictoryRoadNames.MatchesChoice(choice, search.Text ?? "")).ToArray();

    internal void RemoveCharacter(uint id)
    {
        if (people.RemoveAll(choice => choice.Id == id) > 0) FilterCharacters();
    }

    internal void SelectPage(int page)
    {
        if (page < 0 || page >= tabs.Length) return;
        for (int i = 0; i < tabs.Length; i++)
        {
            tabs[i].IsChecked = i == page;
            pagesByTab[i].IsVisible = i == page;
        }
        ResizeToContent();
    }

    // Resize the native window after the selected page has finished updating.
    private void ResizeToContent()
    {
        if (resizePending) return;
        resizePending = true;
        Dispatcher.UIThread.Post(() =>
        {
            resizePending = false;
            if (Content is not Control content || !IsVisible) return;
            content.Measure(new Size(Bounds.Width > 0 ? Bounds.Width : Width, double.PositiveInfinity));
            double height = Math.Max(MinHeight, Math.Ceiling(content.DesiredSize.Height));
            if (Math.Abs(Height - height) >= 1) Height = height;
        }, DispatcherPriority.Background);
    }

    internal void SetHeadPackage(string? code)
    {
        if (appliedPackage == code) return;
        appliedPackage = code;
        packageCode.Text = code ?? "";
        packageError.IsVisible = false;
    }

    internal void UpdateQuality(CharacterModel? model)
    {
        updating = true;
        try
        {
            highQuality.IsVisible = model?.HasHighQuality == true;
            highQuality.IsEnabled = model?.HasStandard == true && appliedPackage is null;
            highQuality.IsChecked = model?.UsesHighQuality == true;

        }
        finally { updating = false; }
        ResizeToContent();
    }

    internal void UpdateOutfit(int versionCount, int version, string[] kits, int kit,
        bool isKeeper, bool isWorn, bool showKeeper, bool showWorn)
    {
        updating = true;
        try
        {
            versions.ItemsSource = Enumerable.Range(1, versionCount).Select(number => number.ToString()).ToArray();
            versions.SelectedIndex = versionCount > 0 ? version : -1;
            versions.IsVisible = versionCount > 1;
            outfits.ItemsSource = kits;
            outfits.SelectedIndex = kits.Length > 0 ? kit : -1;
            keeper.IsVisible = showKeeper;
            worn.IsVisible = showWorn;
            keeper.IsChecked = isKeeper;
            worn.IsChecked = isWorn;
        }
        finally { updating = false; }
        ResizeToContent();
    }

    private void AddTab(int index, string key, Control content)
    {
        var tab = new ToggleButton { HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            MinHeight = 32 };
        BindText(tab, ContentControl.ContentProperty, key);
        tab.Click += (_, _) => SelectPage(index);
        tabs[index] = tab;
        pagesByTab[index] = content;
        headers.Children.Add(tab);
        Grid.SetColumn(tab, index);
        pages.Children.Add(content);
    }

    private void AddExpressionControl(StackPanel row, StackPanel control, string key, Action<int> select)
    {
        var label = new TextBlock();
        BindText(label, TextBlock.TextProperty, key);
        row.Children.Add(label);
        for (int slot = 0; slot < CharacterModel.ExpressionSlots; slot++)
        {
            int index = slot;
            var button = new ToggleButton { Content = (slot + 1).ToString(), MinWidth = 28,
                Padding = new Thickness(4), HorizontalContentAlignment = HorizontalAlignment.Center };
            button.Click += (_, _) =>
            {
                if (updating) return;
                SetExpression(control, index);
                select(index);
            };
            control.Children.Add(button);
        }
        row.Children.Add(new ScrollViewer { Content = control, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
    }

    private static void SetExpression(StackPanel control, int index)
    {
        for (int i = 0; i < control.Children.Count; i++)
            ((ToggleButton)control.Children[i]).IsChecked = i == index;
    }

    internal void UpdateExpressions(bool hasFace, int selectedFace, bool hasMouth, int selectedMouth, int[]? availableTextures, int selectedTexture)
    {
        updating = true;
        try
        {
            int[] ids = availableTextures ?? [];
            textureRow.IsVisible = ids.Length > 1;
            if (!textureIds.SequenceEqual(ids))
            {
                textureIds = ids;
                textures.Children.Clear();
                foreach (int id in ids)
                {
                    var button = new ToggleButton { Content = id < 0 ? "—" : id.ToString("D2"), MinWidth = 28, Padding = new Thickness(4) };
                    button.Click += (_, _) => { if (!updating) selectTexture?.Invoke(id); };
                    textures.Children.Add(button);
                }
            }
            for (int i = 0; i < textureIds.Length; i++)
                ((ToggleButton)textures.Children[i]).IsChecked = textureIds[i] == selectedTexture;
            faceRow.IsVisible = hasFace;
            mouthRow.IsVisible = hasMouth;
            noExpressions.IsVisible = !hasFace && !hasMouth;
            SetExpression(face, hasFace ? selectedFace : -1);
            SetExpression(mouth, hasMouth ? selectedMouth : -1);
        }
        finally { updating = false; }
        ResizeToContent();
    }

    internal void SetPortrait(SKImage? image)
    {
        uint? id = image?.UniqueId;
        if (portraitId == id) return;
        Bitmap? next = null;
        if (image is not null)
        {
            using var png = image.Encode(SKEncodedImageFormat.Png, 100);
            using var stream = png.AsStream();
            next = new Bitmap(stream);
        }
        portrait.Source = next;
        portraitBitmap?.Dispose();
        portraitBitmap = next;
        portraitId = id;
    }
}
