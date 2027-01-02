using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

using SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad;
using SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad.Chronicle;
using SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad.InMatch;

namespace SiennaEditor;

internal sealed class TextPreviewWindow : Window
{
    private VictoryRoadNames? names;
    private CancellationTokenSource? loadingNames;
    private string? documentLocale;
    private (string[] Folders, string Locale, string? RomanizedLocale, bool UseEnglishFallback, string? SearchLocale)? namesRequest;
    private string renderedBody = "";
    private string renderedSpeaker = "";
    internal Task NamesLoading { get; private set; } = Task.CompletedTask;
    private readonly ChroniclePreviewCanvas canvas = new();
    private readonly InMatchPreviewCanvas matchCanvas = new();
    private readonly TextBox speaker = new();
    private readonly TextBox input = new() { AcceptsReturn = true, MinHeight = 96, MaxHeight = 144, TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox profiles = new() { SelectedIndex = 0 };
    private readonly Button animate = new();
    private readonly Button save = new() { IsVisible = false };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly Stopwatch elapsed = new();
    private readonly Stopwatch backgroundTime = new();
    private readonly Stopwatch sincePaint = new();
    private readonly DispatcherTimer timer = new();
    private CancellationTokenSource? loading;
    private ChronicleAssets? assets;
    private VictoryRoadTextEffects? effects;
    private InMatchAssets? matchAssets;
    private InMatchRenderer? matchRenderer;
    private InMatchPortraits? portraits;
    private CharacterModelLoader? characterModels;
    private readonly ToggleSwitch side = new() { IsChecked = false, VerticalAlignment = VerticalAlignment.Center };
    private bool showsRival;
    private readonly Button chooseCharacter = new();
    private readonly Button chooseClothes = new();
    private readonly Button chooseExpression = new();
    private int faceExpression, mouthExpression, faceTexture = -1;
    private bool followSpeaker = true;
    private bool highQuality = true;
    private string? headPackageCode;
    private (KitLook Look, bool Worn, int FaceTexture, bool HighQuality, string? HeadPackageCode, CharacterModel Model)? loadedModel;
    private MatchAppearanceWindow? appearanceWindow;
    private bool openingAppearance;
    private readonly HashSet<uint> missingPortraits = [];
    private MatchAppearance? savedAppearance;
    private bool appearanceInitialized;
    private uint? selectedCharacter;
    private string? selectedSpeaker;
    private bool worn;
    private bool keeper;
    private IReadOnlyList<CharacterVersion> versions = [];
    private int version;
    private int kit;
    private CancellationTokenSource? loadingPortraits;
    private uint? character;
    private int requestedProfile;
    private VictoryRoadTextLayout? bodyLayout;
    private VictoryRoadLine? nameLayout;
    private string? fieldText;
    private string freeTextDraft = "";
    private string documentFont = "font_def";
    private string font = "font_def";
    private int visibleUnits;
    private double widthRate;
    private bool pendingPaint;
    private bool startOnNextPaint;
    private bool alwaysOnTop;
    private bool showGuides;
    private double presentedBackgroundTime;
    private string? statusKey;
    private IDisposable? statusBinding;
    internal int RenderFps { get; private set; }
    private bool textLayerDirty;
    private bool closed;
    private bool isFreeText = true;
    private PreviewDumpSettings? requested;
    internal Action? Connect { get; set; }
    internal Func<string, Task<bool>>? SaveField { get; set; }
    internal Task Loading { get; private set; } = Task.CompletedTask;
    internal Task PortraitsLoading { get; private set; } = Task.CompletedTask;
    internal bool IsReady => assets is not null || matchAssets is not null;
    private bool UsesInMatchProfile => profiles.SelectedIndex == 1;
    internal string Speaker { get => speaker.Text ?? ""; set => speaker.Text = value; }

    public TextPreviewWindow(int renderFps = PreviewDumpSettings.DefaultRenderFps)
    {
        Title = "TextPreview";
        Width = 984;
        MinWidth = 430;
        SizeToContent = SizeToContent.Height;
        ShowInTaskbar = false;
        BindText(profiles, AutomationProperties.NameProperty, "Ui.Profile");
        BindText(speaker, AutomationProperties.NameProperty, "Ui.Speaker");
        BindText(input, AutomationProperties.NameProperty, "Ui.PreviewText");
        foreach (string nameKey in (ReadOnlySpan<string>)[ChronicleProfile.NameKey, InMatchProfile.NameKey])
        {
            var profile = new ComboBoxItem();
            BindText(profile, ContentControl.ContentProperty, nameKey);
            profiles.Items.Add(profile);
        }
        profiles.SelectedIndex = 0;
        profiles.SelectionChanged += (_, _) =>
        {
            if (profiles.SelectedIndex >= 0) UpdateText();
        };
        RenderFps = renderFps;
        animate.Content = CreateActionIcon(StreamGeometry.Parse("F0 M16,37.85V9.85L38,23.85Z M19,32.4L32.45,23.85L19,15.3Z"));
        BindText(animate, AutomationProperties.NameProperty, "Ui.TypewriteText");
        BindText(animate, ToolTip.TipProperty, "Ui.TypewriteText");

        animate.Click += (_, _) => StartAnimation();
        BindText(side, ToggleSwitch.OffContentProperty, "Ui.LeftSide");
        BindText(side, ToggleSwitch.OnContentProperty, "Ui.RightSide");
        BindText(side, AutomationProperties.NameProperty, "Ui.PreviewDialogueSide");
        side.IsCheckedChanged += (_, _) => ShowSide(side.IsChecked == true);
        SetupAppearanceButton(chooseCharacter, "Ui.Speaker", "M21,44V30H17V17.35q0-1.24 0.88-2.12T20,14.35h8q1.24,0 2.12,0.88T31,17.35V30H27V44H21Zm3-32.7q-1.5,0-2.58-1.07T20.35,7.65t1.07-2.58T24,4t2.58,1.07t1.07,2.58t-1.07,2.58T24,11.3Z", 0);
        SetupAppearanceButton(chooseClothes, "Ui.PreviewClothes", "M5.5,40q-0.65,0-1.08-0.42T4,38.5q0-0.35 0.15-0.65T4.6,37.3L22.5,23.25V20.5q0-0.6 0.43-1.05T23.95,19q1.7,0 2.88-1.18T28,14.95q0-1.65-1.17-2.8T24,11t-2.82,1.17T20,15H17q0-2.9 2.05-4.95T24,8t4.95,2.02T31,14.95q0,2.45-1.55,4.33T25.5,21.85v1.4L43.4,37.3q0.3,0.25 0.45,0.55T44,38.5q0,0.65-0.42,1.08T42.5,40H5.5ZM10,37H38L24,25.85L10,37Z", 1);
        SetupAppearanceButton(chooseExpression, "Ui.PreviewFacialExpression", "M31.3,21.35q1.15,0 1.93-0.77T34,18.65t-0.77-1.93T31.3,15.95t-1.93,0.78T28.6,18.65t0.77,1.93t1.93,0.77Zm-14.6,0q1.15,0 1.93-0.77t0.78-1.93t-0.78-1.93T16.7,15.95t-1.92,0.78T14,18.65t0.78,1.93t1.92,0.77ZM30.08,33.17q2.77-1.77 4.02-4.82H13.9q1.3,3.05 4.05,4.82T24,34.95t6.08-1.78ZM16.2,42.43q-3.65-1.57-6.35-4.27T5.58,31.8T4,24t1.58-7.8T9.85,9.85T16.2,5.57T24,4t7.8,1.57t6.35,4.28t4.28,6.35T44,24t-1.57,7.8t-4.28,6.35T31.8,42.43T24,44t-7.8-1.58ZM24,24ZM36.05,36.05Q41,31.1 41,24T36.05,11.95T24,7T11.95,11.95T7,24t4.95,12.05T24,41t12.05-4.95Z", 2);
        using (var icon = Avalonia.Platform.AssetLoader.Open(new Uri("avares://Sienna Editor/Assets/save.png")))
        {
            var bitmap = new Bitmap(icon);
            Closed += (_, _) => bitmap.Dispose();
            var mask = new ImageBrush(bitmap);
            var symbol = new Avalonia.Controls.Shapes.Rectangle { Width = 16, Height = 16, OpacityMask = mask };
            symbol.Bind(Avalonia.Controls.Shapes.Shape.FillProperty, Application.Current!.GetResourceObservable("TextBrush"));
            save.Content = symbol;
        }
        BindText(save, AutomationProperties.NameProperty, "Ui.Save");
        BindText(save, ToolTip.TipProperty, "Ui.Save");
        save.Click += async (_, _) =>
        {
            if (SaveField is not { } saveValue) return;
            save.IsEnabled = false;
            try
            {
                if (!await saveValue(input.Text ?? "")) SetStatus("Ui.CouldNotSavePreviewField");
                else Relayout();
            }
            finally
            {
                save.IsEnabled = true;
            }
        };
        input.TextChanged += (_, _) => UpdateText();
        speaker.TextChanged += (_, _) => UpdateText();
        timer.Tick += (_, _) => RenderFrame();
        PropertyChanged += (_, change) =>
        {
            if (change.Property == WindowStateProperty || change.Property == IsVisibleProperty)
                RenderFrame();
        };
        var activation = IsActiveProperty.Changed.AddClassHandler<Window>((_, _) =>
        {
            if (alwaysOnTop) Dispatcher.UIThread.Post(UpdateTopmost);
        });
        Closed += (_, _) =>
        {
            savedAppearance = Appearance;
            closed = true;
            appearanceWindow?.Close();
            activation.Dispose();
            statusBinding?.Dispose();
            loading?.Cancel();
            loadingNames?.Cancel();
            ClearAssets();
            ClearPortraits();
        };
    }

    private static Control CreateActionIcon(Geometry data)
    {
        var path = new Avalonia.Controls.Shapes.Path { Data = data, Width = 16, Height = 16, Stretch = Stretch.Uniform };
        path.Bind(Avalonia.Controls.Shapes.Shape.FillProperty, Application.Current!.GetResourceObservable("TextBrush"));
        return path;
    }

    internal void SetPreferences(PreviewDumpSettings settings)
    {
        if (!appearanceInitialized)
        {
            appearanceInitialized = true;
            savedAppearance = settings.Appearance;
            selectedCharacter = savedAppearance?.Character;
            selectedSpeaker = speaker.Text;
            side.IsChecked = savedAppearance?.Rival == true;
        }
        bool followChanged = followSpeaker != settings.FollowSpeaker;
        followSpeaker = settings.FollowSpeaker;
        if (followChanged && followSpeaker && matchAssets is not null) RefreshPortraits();
        alwaysOnTop = settings.AlwaysOnTop;
        if (showGuides != settings.ShowGuides)
        {
            showGuides = settings.ShowGuides;
            textLayerDirty = true;
            QueuePaint();
        }
        if (requested is not null)
            requested = requested with { RenderFps = settings.RenderFps, AlwaysOnTop = settings.AlwaysOnTop };
        UpdateTopmost();
        bool rateChanged = RenderFps != settings.RenderFps;
        RenderFps = settings.RenderFps;
        if (rateChanged && timer.IsEnabled) ScheduleTick();
    }

    private void UpdateTopmost()
    {
        if (closed) return;
        bool topmost = IsReady && alwaysOnTop &&
            Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop &&
            desktop.Windows.Any(window => window.IsActive);
        Topmost = topmost;
        if (appearanceWindow is { } picker) picker.Topmost = topmost;
    }

    public void SetSource(bool freeText, string? text, string fontName, PreviewDumpSettings settings, bool newField = false, string? language = null)
    {
        SetPreferences(settings);
        bool changingMode = isFreeText != freeText;
        if (changingMode && isFreeText) freeTextDraft = input.Text ?? "";
        isFreeText = freeText;
        documentFont = fontName;
        documentLocale = language;
        save.IsVisible = !freeText;
        if (freeText && changingMode)
            input.Text = freeTextDraft;
        else if (!freeText && (changingMode || newField))
        {
            fieldText = text;
            input.Text = text ?? "";
        }
        else if (!freeText)
            SyncFieldText(text);
        RefreshNames(settings);
        RefreshFont(settings);
    }

    public void UpdateResources(PreviewDumpSettings settings)
    {
        SetPreferences(settings);
        RefreshNames(settings);
        RefreshFont(settings);
    }

    private void RefreshNames(PreviewDumpSettings settings)
    {
        string uiLocale = UiText.CurrentLanguage.Code == "es-ES" ? "es" : "en";
        string internationalLocale = documentLocale switch
        {
            null => ChronicleProfile.LanguageForCulture(UiText.SystemCulture),
            "ja" => uiLocale,
            _ => documentLocale
        };
        bool useJapanese = settings.NameStyle == PreviewNameStyle.Japanese;
        string locale = useJapanese ? "ja" : internationalLocale;
        string? romanizedLocale = documentLocale != "ja" && internationalLocale != "ja" ? internationalLocale : null;
        bool useEnglishFallback = documentLocale is null && !useJapanese && locale != "en";
        string? searchLocale = UsesInMatchProfile ? internationalLocale : null;
        if (namesRequest is { } prior && prior.Locale == locale && prior.RomanizedLocale == romanizedLocale &&
            prior.UseEnglishFallback == useEnglishFallback && prior.SearchLocale == searchLocale && prior.Folders.SequenceEqual(settings.Folders))
            return;

        loadingNames?.Cancel();
        names = null;
        namesRequest = null;
        NamesLoading = Task.CompletedTask;
        if (settings.IsEmpty || input.Text?.Contains('<') != true && speaker.Text?.Contains('<') != true &&
            searchLocale is null)
            return;

        namesRequest = (settings.Folders, locale, romanizedLocale, useEnglishFallback, searchLocale);
        NamesLoading = LoadNamesAsync(settings, locale, romanizedLocale, useEnglishFallback, searchLocale);
    }

    private async Task LoadNamesAsync(PreviewDumpSettings settings, string locale, string? romanizedLocale, bool useEnglishFallback,
        string? searchLocale)
    {
        using var request = new CancellationTokenSource();
        loadingNames = request;
        try
        {
            VictoryRoadNames? loaded = await Task.Run(() =>
                VictoryRoadNames.Load(settings, locale, request.Token, romanizedLocale, searchLocale) ??
                (useEnglishFallback ? VictoryRoadNames.Load(settings, "en", request.Token, "en", searchLocale) : null),
                request.Token);
            if (closed || request.IsCancellationRequested) return;
            names = loaded;
            if (requested is { } current) RefreshFont(current);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            InvalidOperationException or ArgumentException or FormatException or OverflowException or KeyNotFoundException)
        {
            Trace.WriteLine(error);
        }
        finally
        {
            if (ReferenceEquals(loadingNames, request)) loadingNames = null;
        }
    }

    private string EffectiveFont() =>
        documentFont == "font_def" && (VictoryRoadFont.HasJapaneseReading(renderedBody) || VictoryRoadFont.HasJapaneseReading(renderedSpeaker))
            ? "font_ja"
            : documentFont;

    private void RefreshFont(PreviewDumpSettings settings)
    {
        renderedBody = names?.Expand(input.Text ?? "") ?? input.Text ?? "";
        renderedSpeaker = names?.Expand(speaker.Text ?? "") ?? speaker.Text ?? "";
        string effectiveFont = EffectiveFont();
        bool sameFolders = requested is not null && requested.Folders.SequenceEqual(settings.Folders);
        requested = settings;
        if (!sameFolders)
        {
            ClearPortraits();
            characterModels = null;
            missingPortraits.Clear();
        }
        if (sameFolders && font == effectiveFont && requestedProfile == profiles.SelectedIndex)
        {
            Relayout();
            return;
        }

        font = effectiveFont;
        requestedProfile = profiles.SelectedIndex;
        bool keepEditor = sameFolders && Content is StackPanel panel && panel.Children.Contains(input);
        Loading = ReloadAsync(settings, keepEditor);
    }

    private void UpdateText()
    {
        if (requested is not { } settings) return;
        RefreshNames(settings);
        RefreshFont(settings);
    }

    public void UpdateField(string? text)
    {
        if (isFreeText || fieldText == text) return;
        SyncFieldText(text);
        UpdateText();
    }

    private void SyncFieldText(string? text)
    {
        bool followsField = (input.Text ?? "") == (fieldText ?? "");
        fieldText = text;
        if (followsField) input.Text = text ?? "";
    }

    private async Task ReloadAsync(PreviewDumpSettings settings, bool keepEditor)
    {
        loading?.Cancel();
        if (!keepEditor) ClearAssets();
        if (settings.IsEmpty)
        {
            ShowConnection();
            return;
        }
        using var request = new CancellationTokenSource();
        loading = request;
        if (!keepEditor) ShowConnection("Ui.LoadingPreview", connecting: true);
        try
        {
            string fontName = font;
            bool inMatch = UsesInMatchProfile;
            IDisposable loaded = inMatch
                ? await Task.Run(() => InMatchAssets.Load(settings, fontName, request.Token), request.Token)
                : await Task.Run(() => ChronicleAssets.Load(settings, fontName, request.Token), request.Token);
            if (closed || request.IsCancellationRequested)
            {
                loaded.Dispose();
                return;
            }
            if (keepEditor) ClearAssets();
            if (loaded is InMatchAssets match)
            {
                matchAssets = match;
                matchRenderer = new(match);
            }
            else if (loaded is ChronicleAssets chronicle)
            {
                assets = chronicle;
                effects = new(chronicle.Font, chronicle.Atlas, ChroniclePreviewCanvas.FrameWidth, ChroniclePreviewCanvas.PanelHeight);
                canvas.ShowBackground(new ChronicleBackdropView(chronicle.Background));
                using var cursorPng = new MemoryStream(chronicle.Cursor, writable: false);
                canvas.ShowCursor(new Bitmap(cursorPng));
            }
            Control shown = inMatch ? matchCanvas : canvas;
            side.IsVisible = inMatch;
            UpdateAppearanceControls();
            if (!keepEditor) ShowEditor(shown);
            else if (Content is StackPanel editor && !ReferenceEquals(editor.Children[0], shown)) editor.Children[0] = shown;
            UpdateTopmost();
            presentedBackgroundTime = 0;
            Relayout();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (request.IsCancellationRequested) return;
            Trace.WriteLine(error);
            ClearAssets();
            if (keepEditor)
                SetStatus("Ui.CouldNotLoadTheGameResources");
            else
                ShowConnection("Ui.CouldNotLoadTheGameResources");
        }
        finally
        {
            if (ReferenceEquals(loading, request)) loading = null;
        }
    }

    private void ShowConnection(string key = "Ui.ConnectTheDumpToUseThisProfile", bool connecting = false)
    {
        DetachEditorControls();
        var connect = new Button { HorizontalAlignment = HorizontalAlignment.Center };
        BindText(connect, ContentControl.ContentProperty, "Ui.Connect");
        var message = new TextBlock { TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
        BindText(message, TextBlock.TextProperty, key, ChronicleProfile.Game);
        connect.Click += (_, _) => Connect?.Invoke();
        Content = new StackPanel
        {
            Margin = new Thickness(24), Spacing = 12,
            Children =
            {
                message, connect
            }
        };
        connect.IsVisible = !connecting;
    }

    private void DetachEditorControls()
    {
        if (Content is StackPanel existing)
        {
            foreach (var row in existing.Children.OfType<Panel>()) row.Children.Clear();
            existing.Children.Clear();
        }
    }

    private void ShowEditor(Control shown)
    {
        DetachEditorControls();
        var row = new Grid { ColumnDefinitions = new("Auto,Auto,Auto,*"), ColumnSpacing = 8 };
        var profileLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        BindText(profileLabel, TextBlock.TextProperty, "Ui.Profile");
        Add(row, profileLabel, 0);
        Add(row, profiles, 1);
        var speakerLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        BindText(speakerLabel, TextBlock.TextProperty, "Ui.Speaker");
        Add(row, speakerLabel, 2);
        Add(row, speaker, 3);
        UpdateAppearanceControls();
        var actions = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 8 };
        Add(actions, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { animate, save } }, 0);
        Add(actions, new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 4,
            HorizontalAlignment = HorizontalAlignment.Right, Children = { side, chooseCharacter, chooseClothes, chooseExpression } }, 1);
        Content = new StackPanel
        {
            Margin = new Thickness(12), Spacing = 8,
            Children =
            {
                shown, row, input,
                actions,
                status
            }
        };
    }

    private static void Add(Grid grid, Control item, int column)
    {
        Grid.SetColumn(item, column);
        grid.Children.Add(item);
    }

    private void Relayout()
    {
        StopAnimation();
        if ((matchAssets?.Font ?? assets?.Font) is not { } currentFont) return;
        bodyLayout = currentFont.Layout(renderedBody);
        var name = currentFont.Layout(renderedSpeaker, reserveRubyWidth: false);
        nameLayout = name.Lines[0];
        textLayerDirty = true;
        visibleUnits = bodyLayout.Count;
        widthRate = ChroniclePreviewCanvas.WidthRate(bodyLayout, currentFont.HorizontalScale);
        animate.IsEnabled = visibleUnits > 0;
        SetStatus(bodyLayout.Missing.Count + name.Missing.Count > 0 ? "Ui.SomeCharactersAreMissingFromTheFont" : null);
        if (matchAssets is not null) RefreshPortraits();
        QueuePaint();
    }

    /// <summary>The player's team speaks from the left and the rival from the right.</summary>
    private void ShowSide(bool rival)
    {
        showsRival = rival;
        if (matchRenderer is null) return;
        textLayerDirty = true;
        QueuePaint();
    }

    private void RefreshPortraits()
    {
        // Until the names are read, the character cannot be told apart from an unknown one.
        if (requested is not { } settings || !NamesLoading.IsCompleted && names is null) return;
        if (selectedSpeaker != speaker.Text && followSpeaker)
        {
            selectedCharacter = null;
            selectedSpeaker = null;
        }
        uint? next = selectedCharacter ?? (followSpeaker ? names?.Character(speaker.Text ?? "") : character);
        if (next == character) return;
        if (character is not null && CurrentKit is not null) savedAppearance = Appearance;
        ClearPortraits();
        character = next;
        if (next is { } id) PortraitsLoading = LoadPortraitsAsync(characterModels ??= new(settings), names!.Namesakes(id));
    }

    private async Task LoadPortraitsAsync(CharacterModelLoader models, IReadOnlyList<uint> namesakes)
    {
        loadingPortraits?.Cancel();
        using var request = new CancellationTokenSource();
        loadingPortraits = request;
        var token = request.Token;
        InMatchPortraits? loaded = null;
        try
        {
            if (versions.Count == 0)
            {
                var found = await Task.Run(() => models.Versions(namesakes, token), token);
                if (closed || request.IsCancellationRequested) return;
                versions = found;
                if (found.Count > 0)
                {
                    if (savedAppearance is { } saved)
                    {
                        version = Math.Max(0, found.ToList().FindIndex(entry => entry.Character == saved.Version));
                        ChooseDefaultKit();
                        int restored = found[version].Kits.ToList().FindIndex(entry =>
                            entry.Look(saved.Keeper).Uniform == saved.Uniform &&
                            (saved.Character != character || entry.Look(saved.Keeper).Model == saved.Model));
                        if (restored >= 0)
                        {
                            kit = restored;
                            keeper = saved.Keeper;
                            worn = saved.Worn && CurrentKit?.Look(keeper).HasWornCopy == true;

                        }
                    }
                    else ChooseDefaultKit();
                    if (savedAppearance is { } appearance)
                    {
                        faceExpression = Math.Clamp(appearance.Expression, 0, CharacterModel.ExpressionSlots - 1);
                        mouthExpression = Math.Clamp(appearance.MouthExpression ?? appearance.Expression, 0, CharacterModel.ExpressionSlots - 1);
                        faceTexture = appearance.FaceTexture;
                        highQuality = appearance.HighQuality;
                        headPackageCode = appearance.Character == character ? appearance.HeadPackageCode : null;
                    }
                }
            }
            UpdateAppearanceControls();
            if (versions.Count > 0)
            {
                var shown = versions[version].Kits[kit].Look(keeper);
                bool isWorn = worn;
                var cached = loadedModel;
                int requestedFace = faceExpression, requestedMouth = mouthExpression, requestedTexture = faceTexture;
                bool requestedQuality = highQuality;
                string? requestedPackage = headPackageCode;
                var result = await Task.Run(async () =>
                {
                    CharacterModel? model = cached is { } prior && prior.Look == shown && prior.Worn == isWorn && prior.FaceTexture == requestedTexture && prior.HighQuality == requestedQuality && prior.HeadPackageCode == requestedPackage
                        ? prior.Model : await models.Load(shown, isWorn, token, requestedTexture, requestedQuality, requestedPackage);
                    if (model is null) return (Model: model, Portraits: (InMatchPortraits?)null);
                    var left = CharacterPortrait.Render(model, InMatchProfile.PortraitSize, facesLeft: false, token, requestedFace, requestedMouth);
                    try
                    {
                        var right = CharacterPortrait.Render(model, InMatchProfile.PortraitSize, facesLeft: true, token, requestedFace, requestedMouth);
                        return (Model: model, Portraits: new InMatchPortraits(left, right));
                    }
                    catch
                    {
                        left.Dispose();
                        throw;
                    }
                }, token);
                loaded = result.Portraits;
                if (!request.IsCancellationRequested && result.Model is null && headPackageCode is null && character is { } missing)
                {
                    missingPortraits.Add(missing);
                    appearanceWindow?.RemoveCharacter(missing);
                }
                if (!request.IsCancellationRequested && result.Model is { } ready)
                {
                    loadedModel = (shown, isWorn, requestedTexture, requestedQuality, requestedPackage, ready);
                    if (ready.FaceTextures is { } available && !available.Contains(faceTexture))
                        faceTexture = -1;
                }
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error)
        {
            // The text can still be checked without its character.
            Trace.WriteLine(error);
        }
        finally
        {
            if (ReferenceEquals(loadingPortraits, request)) loadingPortraits = null;
        }

        if (closed || request.IsCancellationRequested)
        {
            loaded?.Dispose();
            return;
        }
        portraits?.Dispose();
        portraits = loaded;
        UpdateAppearanceControls();
        textLayerDirty = true;
        QueuePaint();
    }

    private CharacterKit? CurrentKit => versions.Count == 0 ? null : versions[version].Kits[kit];

    internal MatchAppearance? Appearance => CurrentKit?.Look(keeper) is { } look
        ? new(character, versions[version].Character, look.Uniform, look.Model, keeper, worn, showsRival, faceExpression, mouthExpression, faceTexture, highQuality, headPackageCode)
        : character is { } selected ? new(selected, null, null, null, false, false, showsRival)
        : savedAppearance is { } previous ? previous with { Rival = showsRival }
        : showsRival ? new(null, null, null, null, false, false, true) : null;

    private void ChooseDefaultKit()
    {
        kit = versions[version].FirstKit;
        keeper = versions[version].IsKeeper;
        worn = false;
    }

    private void ReloadPortraits()
    {
        if (characterModels is { } models && versions.Count > 0)
        {
            savedAppearance = Appearance;
            PortraitsLoading = LoadPortraitsAsync(models, []);
        }
    }

    private void SetupAppearanceButton(Button button, string key, string geometry, int page)
    {
        var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        BindText(label, TextBlock.TextProperty, key);
        button.VerticalAlignment = VerticalAlignment.Center;
        button.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6,
            Children = { CreateActionIcon(StreamGeometry.Parse(geometry)), label } };
        button.Click += async (_, _) => await OpenAppearance(page);
    }

    private async Task OpenAppearance(int page)
    {
        if (!UsesInMatchProfile || names is null || requested is not { } settings) return;
        if (appearanceWindow is { } open)
        {
            open.SelectPage(page);
            open.Activate();
            return;
        }
        if (openingAppearance) return;
        openingAppearance = true;
        var currentNames = names;
        var models = characterModels ??= new(settings);
        VictoryRoadNames.CharacterChoice[] choices;
        try
        {
            choices = await Task.Run(() =>
            {
                var all = currentNames.Choices().ToArray();
                var available = models.AvailableCharacters(all.Select(choice => choice.Id), CancellationToken.None);
                return all.Where(choice => available.Contains(choice.Id)).ToArray();
            });
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            InvalidOperationException or ArgumentException or FormatException or OverflowException or KeyNotFoundException)
        {
            Trace.WriteLine(error);
            return;
        }
        finally { openingAppearance = false; }
        if (closed || !UsesInMatchProfile || !ReferenceEquals(names, currentNames)) return;
        var picker = new MatchAppearanceWindow(choices.Where(choice => !missingPortraits.Contains(choice.Id)), choice =>
        {
            selectedCharacter = choice.Id;
            selectedSpeaker = choice.Name;
            speaker.Text = choice.Name;
            RefreshPortraits();
        }, selected =>
        {
            version = selected;
            ChooseDefaultKit();
            ReloadPortraits();
        }, selected =>
        {
            kit = selected;
            if (CurrentKit is { } choice)
            {
                if (choice.Fielder == choice.Keeper) keeper = false;
                if (!choice.Look(keeper).HasWornCopy) worn = false;
            }
            ReloadPortraits();
        }, enabled => { keeper = enabled; if (CurrentKit?.Look(keeper).HasWornCopy != true) worn = false; ReloadPortraits(); },
            enabled => { worn = enabled; ReloadPortraits(); },
            selected => { faceExpression = selected; ReloadPortraits(); },
            selected => { mouthExpression = selected; ReloadPortraits(); },
            selected => { faceTexture = selected; ReloadPortraits(); },
            enabled => { highQuality = enabled; ReloadPortraits(); },
            async code =>
            {
                uint? requestedCharacter = character;
                try
                {
                    if (code is not null && await Task.Run(() => models.ResolveHeadPackage(code, CancellationToken.None)) is null)
                        return false;
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    Trace.WriteLine(error);
                    return false;
                }
                if (closed || requestedCharacter != character) return false;
                headPackageCode = code;
                if (code is not null) highQuality = true;
                ReloadPortraits();
                return true;
            });
        appearanceWindow = picker;
        picker.Topmost = Topmost;
        UiPalette.BindWindow(picker);
        picker.Closed += (_, _) => { if (ReferenceEquals(appearanceWindow, picker)) appearanceWindow = null; };
        UpdateAppearanceControls();
        picker.SelectPage(page);
        picker.Show(this);
    }

    private void UpdateAppearanceControls()
    {
        bool inMatch = UsesInMatchProfile;
        chooseCharacter.IsVisible = chooseClothes.IsVisible = chooseExpression.IsVisible = inMatch;
        chooseCharacter.IsEnabled = names is not null;
        chooseClothes.IsEnabled = CurrentKit is not null;
        chooseExpression.IsEnabled = CurrentKit is not null;
        if (!inMatch)
        {
            appearanceWindow?.Close();
            return;
        }
        if (appearanceWindow is { } picker)
        {
            var kits = versions.Count > 0 ? versions[version].Kits : [];
            picker.UpdateOutfit(versions.Count, version,
                kits.Select(choice =>
                {
                    string label = names?.Uniform(choice.Id) ?? names?.Team(choice.Team) ?? choice.Code ?? Translate("Ui.DefaultUniform");
                    return choice.Look(keeper).IsSecond ? $"{label} ({Translate("Ui.SecondUniform")})" : label;
                }).ToArray(),
                kit, keeper, worn, CurrentKit is { } current && current.Fielder != current.Keeper,
                CurrentKit?.Look(keeper).HasWornCopy == true);
            var model = loadedModel?.Model;
            picker.SetHeadPackage(headPackageCode);
            picker.UpdateQuality(model);
            picker.UpdateExpressions(model?.SupportsExpression(ExpressionSurface.Face) == true, faceExpression,
                model?.SupportsExpression(ExpressionSurface.Mouth) == true, mouthExpression, model?.FaceTextures, faceTexture);
            picker.SetPortrait(portraits?.Rival);
        }
    }

    private void ClearPortraits()
    {
        loadingPortraits?.Cancel();
        portraits?.Dispose();
        portraits = null;
        loadedModel = null;
        faceExpression = mouthExpression = 0;
        faceTexture = -1;
        headPackageCode = null;
        character = null;
        versions = [];
        version = 0;
        kit = 0;
        UpdateAppearanceControls();
    }

    private void SetStatus(string? key)
    {
        if (key == statusKey) return;
        statusKey = key;
        statusBinding?.Dispose();
        statusBinding = key is null ? null : BindText(status, TextBlock.TextProperty, key);
        status.IsVisible = key is not null;
    }

    internal void StartAnimation()
    {
        if (bodyLayout is not { Count: > 0 } || !IsReady) return;
        if (elapsed.IsRunning || startOnNextPaint)
        {
            StopAnimation();
            visibleUnits = bodyLayout.Count;
            QueuePaint();
            return;
        }
        visibleUnits = 0;
        startOnNextPaint = true;
        QueuePaint();
    }

    private TimeSpan FramePeriod => TimeSpan.FromSeconds(1d / RenderFps);

    private void QueuePaint()
    {
        pendingPaint = true;
        RenderFrame();
    }

    private void RenderFrame()
    {
        if (!IsReady || !IsVisible || WindowState == WindowState.Minimized)
        {
            backgroundTime.Stop();
            elapsed.Stop();
            timer.Stop();
            return;
        }

        backgroundTime.Start();
        if (elapsed.ElapsedTicks != 0) elapsed.Start();
        if (!sincePaint.IsRunning || sincePaint.Elapsed >= FramePeriod)
        {
            sincePaint.Restart();
            presentedBackgroundTime = Math.Floor(backgroundTime.Elapsed.TotalSeconds * RenderFps) / RenderFps;
            canvas.SetBackgroundTime(presentedBackgroundTime);
            if (elapsed.IsRunning && bodyLayout is { } layout)
            {
                int next = VictoryRoadTypewriter.VisibleAtFrame(elapsed.Elapsed.TotalSeconds, RenderFps, layout.Count);
                pendingPaint |= next != visibleUnits;
                visibleUnits = next;
                if (next == layout.Count) elapsed.Reset();
            }

            if (pendingPaint)
            {
                Paint();
                pendingPaint = false;
                if (startOnNextPaint)
                {
                    startOnNextPaint = false;
                    elapsed.Restart();
                }
            }
        }

        ScheduleTick();
    }

    private void ScheduleTick()
    {
        TimeSpan remaining = FramePeriod - sincePaint.Elapsed;
        timer.Interval = remaining > TimeSpan.Zero ? remaining : TimeSpan.FromMilliseconds(1);
        timer.Start();
    }

    private void Paint()
    {
        if (matchRenderer is not null && bodyLayout is not null && nameLayout is not null)
        {
            matchCanvas.Show(matchRenderer.Render(bodyLayout, nameLayout, visibleUnits, portraits, showsRival, showGuides));
            textLayerDirty = false;
            return;
        }
        if (effects is null || assets is null || bodyLayout is null || nameLayout is null) return;
        double origin = ChroniclePreviewCanvas.TextOrigin(widthRate);
        if (textLayerDirty)
        {
            canvas.ShowText(ChronicleTextEffects.Render(effects, assets.Font, bodyLayout, nameLayout, bodyLayout.Count, origin));
            textLayerDirty = false;
        }
        canvas.ShowReveal(bodyLayout, origin, assets.Font.HorizontalScale, visibleUnits);
        canvas.SetCursorBounds(visibleUnits > 0 && visibleUnits == bodyLayout.Count
            ? ChroniclePreviewCanvas.ConfirmationBounds(bodyLayout.Lines.Count, widthRate)
            : null);
    }

    private void StopAnimation()
    {
        elapsed.Reset();
        startOnNextPaint = false;
        pendingPaint = false;
    }

    private void ClearAssets()
    {
        StopAnimation();
        timer.Stop();
        backgroundTime.Reset();
        sincePaint.Reset();
        Topmost = false;
        canvas.ShowText(null);
        canvas.ShowBackground(null);
        canvas.ShowCursor(null);
        effects?.Dispose();
        effects = null;
        assets?.Dispose();
        assets = null;
        matchCanvas.Show(null);
        matchRenderer?.Dispose();
        matchRenderer = null;
        matchAssets?.Dispose();
        matchAssets = null;
        bodyLayout = null;
        nameLayout = null;
    }
}
