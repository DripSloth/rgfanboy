using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using RGfanboy.Discovery;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.UI;

namespace RGfanboy_Desktop;

public sealed partial class MainPage
{
    private static readonly (string Name, string Hex)[] LightingPresets =
    [
        ("Ice blue", "#408BFF"), ("Teal", "#12C9BD"), ("Sage", "#87C69A"), ("Violet", "#B45CFF"),
        ("Indigo", "#6259EE"), ("Rose", "#FF4488"), ("Red", "#FF2424"), ("Amber", "#FFA52C"),
        ("Peach", "#FF9B78"), ("Warm white", "#FFD9AD"), ("Cool white", "#CAE9FF"), ("White", "#FFFFFF")
    ];
    private static readonly (string Name, string Primary, string Secondary, int Period)[] LightingThemes =
    [
        ("Aurora", "#12C9BD", "#B45CFF", 10), ("Ember", "#C91432", "#FFA52C", 8),
        ("Glacier", "#3477EE", "#CAE9FF", 12), ("Dusk", "#6259EE", "#FF4488", 10)
    ];
    private static readonly LightingEffect DefaultEffect = new(LightingPattern.Solid, 0xFF8B40, 0xFF5CB4, 6);
    private static readonly TimeSpan LightingFrameInterval = TimeSpan.FromMilliseconds(125);
    private readonly Dictionary<string, LightingEffect> lightingDrafts = [];
    private readonly Dictionary<string, (RadioButton Select, CheckBox Include, TextBlock State, Border Swatch)> lightingTiles = [];
    private readonly LightingPlayback lightingPlayback = new();
    private readonly Dictionary<string, MsiLightingOutput?> confirmedLighting = [];
    private readonly Stopwatch lightingClock = Stopwatch.StartNew();
    private bool lightingUiReady;
    private bool loadingLighting;
    private bool syncingPicker;
    private bool lightingChecked;
    private bool lightingPumpRunning;
    private int lightingTileColumns;
    private string? lightingReadError;

    private RgbCommandOptions? RgbOptions() => ParseColour(HexColour?.Text ?? lightingColour);

    private RgbCommandOptions? ParseColour(string text) =>
        RgbCommandOptions.Parse(["rgb", "set", lightingHeader, text.Trim()]);

    private void InitialiseLighting()
    {
        foreach (string header in MsiLightingReport.HeaderNames)
        {
            var title = new RadioButton { GroupName = "LightingHeaders", Tag = header, MinWidth = 0 };
            title.Checked += (_, _) => SelectLightingHeader(header);
            string device = header switch
            {
                "JAF" => "Case fans + strip",
                "JARGB 3" => "Radiator fans + AIO ring",
                _ => "Connection unverified"
            };
            var identity = new TextBlock { Text = device, TextWrapping = TextWrapping.Wrap };
            identity.Style = (Style)Resources["Muted"];
            var state = new TextBlock { Style = (Style)Resources["Muted"] };
            var swatch = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(3) };
            var readout = new Grid { ColumnSpacing = 6, VerticalAlignment = VerticalAlignment.Center };
            readout.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            readout.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(state, 1);
            readout.Children.Add(swatch);
            readout.Children.Add(state);
            var include = new CheckBox { Content = "Group", MinWidth = 0 };
            AutomationProperties.SetName(include, $"Include {header} in group");
            include.Checked += LightingTargetsChanged;
            include.Unchecked += LightingTargetsChanged;
            var body = new StackPanel { Spacing = 4 };
            body.Children.Add(title);
            body.Children.Add(identity);
            body.Children.Add(readout);
            body.Children.Add(include);
            var tile = new Border { Style = (Style)Resources["Surface"], Child = body, Padding = new Thickness(10) };
            LightingTiles.Children.Add(tile);
            lightingTiles.Add(header, (title, include, state, swatch));
        }
        ArrangeLightingTiles(1);
        BuildSwatches(PresetSwatches, LightingPresets, saved: false);
        BuildLightingThemes();
        RefreshSavedSwatches();
        RefreshLightingNames();
        lightingUiReady = true;
        RefreshLightingConnection();
        foreach (var (header, effect) in preferences.AppliedLighting)
            lightingDrafts[header] = effect;
        if (loadedProfileId is null)
            LoadLightingEditor(lightingDrafts.GetValueOrDefault(lightingHeader, DefaultEffect));
        else
            ApplyLightingSettings();
    }

    private void LightingTilesResized(object sender, SizeChangedEventArgs args)
    {
        if (LightingTiles is not null)
            ArrangeLightingTiles(args.NewSize.Width >= 735 ? 4 : args.NewSize.Width >= 365 ? 2 : 1);
    }

    private void ArrangeLightingTiles(int columns)
    {
        if (lightingTileColumns == columns)
            return;
        lightingTileColumns = columns;
        ArrangeGrid(LightingTiles, columns);
    }

    private static void ArrangeGrid(Grid grid, int columns)
    {
        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Clear();
        for (int column = 0; column < columns; column++)
            grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        for (int index = 0; index < grid.Children.Count; index++)
        {
            if (index % columns == 0)
                grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            var child = (FrameworkElement)grid.Children[index];
            Grid.SetColumn(child, index % columns);
            Grid.SetRow(child, index / columns);
        }
    }

    private void LightingLayoutResized(object sender, SizeChangedEventArgs args)
        => ArrangeColumns(LightingLayout, LightingControlsPanel, args.NewSize.Width, 700);

    private void SelectLightingHeader(string header)
    {
        if (loadingLighting || !lightingUiReady || lightingHeader == header)
            return;
        if (ReadEffect() is { } effect)
            lightingDrafts[lightingHeader] = effect;
        lightingHeader = header;
        LoadLightingEditor(lightingDrafts.GetValueOrDefault(header, DefaultEffect));
    }

    private void ApplyLightingSettings()
    {
        // Profiles store a single header and solid colour.
        uint colour = ParseColour(lightingColour)?.Colour ?? DefaultEffect.Primary;
        var effect = DefaultEffect with { Primary = colour };
        lightingDrafts[lightingHeader] = effect;
        LoadLightingEditor(effect);
    }

    private void LoadLightingEditor(LightingEffect effect)
    {
        loadingLighting = true;
        lightingTiles[lightingHeader].Select.IsChecked = true;
        LightingEditorTitle.Text = preferences.LightingNames.TryGetValue(lightingHeader, out string? name)
            ? $"{name} · {lightingHeader}" : lightingHeader;
        LightingAlias.Text = preferences.LightingNames.GetValueOrDefault(lightingHeader, "");
        PatternPicker.SelectedIndex = (int)effect.Pattern;
        EffectPeriod.Value = effect.PeriodSeconds;
        BoardSpeedPicker.SelectedIndex = (int)effect.BoardSpeed;
        HexColour.Text = ColourText(effect.Primary);
        SecondaryHexColour.Text = ColourText(effect.Secondary);
        BrightnessSlider.Value = effect.BrightnessPercent;
        OpacitySlider.Value = effect.OpacityPercent;
        SwatchTarget.SelectedIndex = 0;
        loadingLighting = false;
        ResetCopyStatus();
        SyncStudioPicker();
        UpdateLightingControls();
    }

    private void RefreshLightingNames()
    {
        foreach (var (header, tile) in lightingTiles)
        {
            string name = preferences.LightingNames.GetValueOrDefault(header, header);
            string caption = name == header ? header : $"{name} · {header}";
            tile.Select.Content = new TextBlock { Text = caption, TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetName(tile.Select, name == header ? $"Edit {header}" : $"Edit {name}, {header}");
        }
    }

    private void SaveAliasClicked(object sender, RoutedEventArgs args)
    {
        string name = LightingAlias.Text.Trim();
        if (name.Any(char.IsControl))
        {
            ShowError("Invalid lighting name", "Enter a name on a single line.");
            return;
        }
        if (SavePreferences(current =>
        {
            var names = new Dictionary<string, string>(current.LightingNames);
            if (name.Length == 0)
                names.Remove(lightingHeader);
            else
                names[lightingHeader] = name;
            return current with { LightingNames = names };
        }))
        {
            RefreshLightingNames();
            LightingAlias.Text = name;
            LightingEditorTitle.Text = name.Length == 0 ? lightingHeader : $"{name} · {lightingHeader}";
        }
    }

    private void BuildSwatches(Grid swatches, IEnumerable<(string Name, string Hex)> choices, bool saved)
    {
        swatches.Children.Clear();
        foreach (var (name, hex) in choices)
        {
            if (ParseColour(hex) is not { } parsed)
                continue;
            var button = CreateSwatch(name, new SolidColorBrush(ToColor(parsed.Colour)));
            AutomationProperties.SetName(button, $"Use {name} {parsed.ColourText}");
            button.Click += (_, _) =>
            {
                if (SwatchInput == HexColour && RgbOptions()?.Colour == parsed.Colour)
                    PreviewSolidEdit();
                else
                    SwatchInput.Text = parsed.ColourText;
            };
            if (saved)
            {
                var menu = new MenuFlyout();
                var remove = new MenuFlyoutItem { Text = $"Remove {parsed.ColourText}" };
                remove.Click += (_, _) =>
                {
                    if (SavePreferences(current => current with { Swatches = current.Swatches.Where(item => item != hex).ToArray() }))
                        RefreshSavedSwatches();
                };
                menu.Items.Add(remove);
                button.ContextFlyout = menu;
            }
            swatches.Children.Add(button);
        }
        ArrangeGrid(swatches, SwatchColumns(swatches.ActualWidth));
    }

    private void BuildLightingThemes()
    {
        foreach (var (name, first, second, period) in LightingThemes)
        {
            uint primary = ParseColour(first)!.Colour;
            uint secondary = ParseColour(second)!.Colour;
            var button = CreateSwatch(name, PaletteBrush([primary, secondary]));
            AutomationProperties.SetName(button, $"Preview {name} crossfade theme");
            button.Click += (_, _) => LoadLightingEditor(LightingLevelDraft() with
            {
                Pattern = LightingPattern.Crossfade, Primary = primary, Secondary = secondary, PeriodSeconds = period
            });
            ThemeSwatches.Children.Add(button);
        }
        ArrangeGrid(ThemeSwatches, 2);
    }

    private static Button CreateSwatch(string name, Brush brush)
    {
        var content = new StackPanel { Spacing = 5 };
        content.Children.Add(new Border { Background = brush, Height = 16, CornerRadius = new CornerRadius(3) });
        content.Children.Add(new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap });
        return new Button
        {
            Content = content,
            Padding = new Thickness(8, 7, 8, 7),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
    }

    private static int SwatchColumns(double width) => width >= 396 ? 4 : width >= 294 ? 3 : 2;

    private void SwatchesResized(object sender, SizeChangedEventArgs args)
    {
        var grid = (Grid)sender;
        int columns = grid == ThemeSwatches ? args.NewSize.Width >= 396 ? 4 : 2 : SwatchColumns(args.NewSize.Width);
        if (columns != grid.ColumnDefinitions.Count)
            ArrangeGrid(grid, columns);
    }

    private void RefreshSavedSwatches()
    {
        BuildSwatches(CustomSwatches, preferences.Swatches.Select(hex => (hex, hex)), saved: true);
        SwatchEmpty.Visibility = CustomSwatches.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private TextBox SwatchInput => SwatchTarget.SelectedIndex == 1 ? SecondaryHexColour : HexColour;

    private void SaveSwatchClicked(object sender, RoutedEventArgs args)
    {
        if (ParseColour(SwatchInput.Text) is not { } option)
        {
            ShowError("Invalid colour", "Enter a six-digit hex colour or choose a colour with the picker.");
            return;
        }
        if (SavePreferences(current =>
        {
            if (current.Swatches.Contains(option.ColourText))
                return current;
            if (current.Swatches.Length >= 12)
                throw new InvalidDataException("Right-click a saved swatch to remove it before saving another colour.");
            return current with { Swatches = [.. current.Swatches, option.ColourText] };
        }))
            RefreshSavedSwatches();
    }

    private void LightingEditorChanged(object sender, SelectionChangedEventArgs args) => UpdateLightingControls();
    private void LightingPeriodChanged(NumberBox sender, NumberBoxValueChangedEventArgs args) => UpdateLightingControls();
    private void LightingLevelChanged(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (!lightingUiReady || loadingLighting)
            return;
        PreviewSolidEdit();
        UpdateLightingControls();
    }

    private void LightingHexChanged(object sender, TextChangedEventArgs args)
    {
        if (!lightingUiReady || loadingLighting)
            return;
        ResetCopyStatus();
        SyncStudioPicker();
        if (ReferenceEquals(sender, HexColour))
            PreviewSolidEdit();
        UpdateLightingControls();
    }
    private void LightingTargetsChanged(object sender, RoutedEventArgs args) => UpdateLightingControls();

    private void ColourTargetChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!lightingUiReady || loadingLighting)
            return;
        ResetCopyStatus();
        SyncStudioPicker();
        UpdateColourRows();
    }

    private void SyncStudioPicker()
    {
        if (ParseColour(SwatchInput.Text) is not { Colour: uint colour } || StudioPicker.Color == ToColor(colour))
            return;
        syncingPicker = true;
        StudioPicker.Color = ToColor(colour);
        syncingPicker = false;
    }

    private void StudioPickerChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        if (lightingUiReady && !loadingLighting && !syncingPicker)
            SwatchInput.Text = $"#{args.NewColor.R:X2}{args.NewColor.G:X2}{args.NewColor.B:X2}";
    }

    private void CopyColourClicked(object sender, RoutedEventArgs args)
    {
        if (ParseColour(SwatchInput.Text) is not { } option)
            return;
        try
        {
            var data = new DataPackage();
            data.SetText(option.ColourText);
            Clipboard.SetContent(data);
            Clipboard.Flush();
            CopyColourStatus.Text = $"Copied {option.ColourText}";
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            CopyColourStatus.Text = "Clipboard unavailable. Select the hex code and try copying it again.";
        }
        CopyColourStatus.Visibility = Visibility.Visible;
    }

    private void ResetCopyStatus() => CopyColourStatus.Visibility = Visibility.Collapsed;

    private static Color ToColor(uint colour) =>
        ColorHelper.FromArgb(255, (byte)colour, (byte)(colour >> 8), (byte)(colour >> 16));

    private static string ColourText(uint colour) => new RgbCommandOptions(null, colour).ColourText;

    private string[] LightingTargets()
    {
        string[] grouped = lightingTiles.Where(entry => entry.Value.Include.IsChecked == true).Select(entry => entry.Key).ToArray();
        return grouped.Length == 0 ? [lightingHeader] : grouped;
    }

    private LightingEffect? ReadEffect()
    {
        var pattern = (LightingPattern)PatternPicker.SelectedIndex;
        bool board = LightingEffect.IsBoardPattern(pattern);
        var primary = RgbOptions();
        var secondary = ParseColour(SecondaryHexColour.Text);
        bool customColour = pattern is not (LightingPattern.Rainbow or LightingPattern.BoardColourRing);
        if (!Enum.IsDefined(pattern) || (customColour && primary is null) ||
            (pattern is LightingPattern.Crossfade or LightingPattern.Alternate && secondary is null) ||
            (board && BoardSpeedPicker.SelectedIndex is < 0 or > 2) ||
            (!board && pattern != LightingPattern.Solid && !IsWholeNumber(EffectPeriod.Value, 2, 60)))
            return null;
        return LightingLevelDraft() with
        {
            Pattern = pattern, Primary = pattern == LightingPattern.BoardColourRing ? 0 : primary?.Colour ?? DefaultEffect.Primary,
            Secondary = secondary?.Colour ?? DefaultEffect.Secondary,
            PeriodSeconds = board || pattern == LightingPattern.Solid ? 6 : (int)EffectPeriod.Value,
            BoardSpeed = board ? (LightingSpeed)BoardSpeedPicker.SelectedIndex : LightingSpeed.Medium
        };
    }

    private LightingEffect LightingLevelDraft() => DefaultEffect with
    {
        BrightnessPercent = (int)(BrightnessSlider?.Value ?? 100),
        OpacityPercent = (int)(OpacitySlider?.Value ?? 100)
    };

    private void UpdateLightingControls()
    {
        if (!lightingUiReady || loadingLighting)
            return;

        var pattern = (LightingPattern)PatternPicker.SelectedIndex;
        bool animated = pattern != LightingPattern.Solid;
        bool board = LightingEffect.IsBoardPattern(pattern);
        bool customColour = pattern is not (LightingPattern.Rainbow or LightingPattern.BoardColourRing);
        bool dualColour = pattern is LightingPattern.Crossfade or LightingPattern.Alternate;
        bool canWrite = HardwareReady && (lightingAvailable || !CanStart(HardwareArea.Lighting));
        string[] targets = LightingTargets();
        bool grouped = lightingTiles.Values.Any(tile => tile.Include.IsChecked == true);

        ReadRgbButton.IsEnabled = !lightingPumpRunning && CanStart(HardwareArea.Lighting);
        ReadRgbButton.Visibility = lightingAvailable ? Visibility.Collapsed : Visibility.Visible;
        EffectPeriod.Visibility = animated && !board ? Visibility.Visible : Visibility.Collapsed;
        BoardSpeedPicker.Visibility = board ? Visibility.Visible : Visibility.Collapsed;
        ColourStudio.Visibility = customColour ? Visibility.Visible : Visibility.Collapsed;
        LightingLevels.Visibility = pattern == LightingPattern.BoardColourRing ? Visibility.Collapsed : Visibility.Visible;
        SwatchTarget.Visibility = dualColour ? Visibility.Visible : Visibility.Collapsed;
        HexColour.Header = dualColour ? "Primary hex" : "Hex colour";
        if (!dualColour)
            SwatchTarget.SelectedIndex = 0;
        UpdateColourRows();
        SyncLighting.Visibility = grouped && animated ? Visibility.Visible : Visibility.Collapsed;
        SetRgbButton.Visibility = animated ? Visibility.Visible : Visibility.Collapsed;
        var effect = ReadEffect();
        SetRgbButton.IsEnabled = canWrite && effect is not null;
        TurnOffRgbButton.IsEnabled = canWrite;
        LightingTargetSummary.Text = string.Join(" · ", targets.Select(header =>
            preferences.LightingNames.TryGetValue(header, out string? name) ? $"{name} ({header})" : header));
        LightingApplyHint.Text = !canWrite ? "Connect the lighting controller to send changes." :
            animated ? "Apply effect to send your changes." : "Colour and level changes update these headers live.";
        LightingPlaybackHint.Visibility = animated ? Visibility.Visible : Visibility.Collapsed;
        LightingPlaybackHint.Text = pattern switch
        {
            LightingPattern.BoardColourRing => "The motherboard plays its own rainbow palette while powered.",
            LightingPattern.BoardBreathing => "The motherboard plays this effect while powered.",
            _ when serviceLease is not null => "RGfanboy plays this effect in the desktop or Windows service.",
            _ => "RGfanboy plays this effect while running, including in the tray."
        };
        AutomationProperties.SetName(TurnOffRgbButton, $"Turn off {string.Join(", ", targets)}");

        BrightnessSlider.Header = $"LED brightness {BrightnessSlider.Value:0}%";
        OpacitySlider.Header = $"Opacity {OpacitySlider.Value:0}%";
        CopyPrimaryHex.IsEnabled = RgbOptions() is not null;
        CopySecondaryHex.IsEnabled = ParseColour(SecondaryHexColour.Text) is not null;
        LightingOutputPreview.Background = effect is null ? null : PreviewBrush(effect);
        LightingPreviewLabel.Text = pattern == LightingPattern.BoardColourRing ? "Palette preview" : "Output preview";
        LightingInputState.Text = pattern switch
        {
            LightingPattern.Rainbow => "Enter a whole cycle time between 2 and 60 seconds.",
            LightingPattern.Solid => "Enter a six-digit hex colour.",
            _ when board => "Choose a board speed and enter any required hex colour.",
            _ => "Enter six-digit hex colours and a whole cycle time between 2 and 60 seconds."
        };
        LightingInputState.Visibility = effect is null ? Visibility.Visible : Visibility.Collapsed;
        RefreshLightingOutput();
    }

    private void UpdateColourRows()
    {
        bool secondary = SwatchTarget.SelectedIndex == 1;
        PrimaryColourRow.Visibility = secondary ? Visibility.Collapsed : Visibility.Visible;
        SecondaryColourRow.Visibility = secondary ? Visibility.Visible : Visibility.Collapsed;
    }

    private static Brush PreviewBrush(LightingEffect effect) => effect.Pattern switch
    {
        LightingPattern.Crossfade or LightingPattern.Alternate =>
            PaletteBrush([effect.OutputColour(effect.Primary), effect.OutputColour(effect.Secondary)]),
        LightingPattern.Rainbow => RainbowBrush(effect),
        LightingPattern.BoardColourRing => RainbowBrush(DefaultEffect with { Pattern = LightingPattern.Rainbow }),
        _ => new SolidColorBrush(ToColor(effect.OutputColour(effect.Primary)))
    };

    private static Brush RainbowBrush(LightingEffect effect) =>
        PaletteBrush(Enumerable.Range(0, 7).Select(index => effect.ColourAt(effect.PeriodSeconds * index / 6d)).ToArray());

    private static Brush PaletteBrush(uint[] colours)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        for (int index = 0; index < colours.Length; index++)
            brush.GradientStops.Add(new GradientStop { Color = ToColor(colours[index]), Offset = index / (colours.Length - 1d) });
        return brush;
    }

    private void RefreshLightingOutput()
    {
        if (!lightingUiReady)
            return;
        foreach (var (header, tile) in lightingTiles)
        {
            bool known = confirmedLighting.TryGetValue(header, out var output);
            string label = output switch
            {
                { Pattern: LightingPattern.BoardColourRing } ring => $"Board colour ring · {ring.Speed}",
                { Pattern: LightingPattern.BoardBreathing } breathing => $"Board breathing · {breathing.Speed}\n{ColourText(breathing.Colour)}",
                { Colour: 0 } => "Off",
                { Colour: uint value } => ColourText(value),
                _ => known ? "Other board mode" : "Awaiting readback"
            };
            if (tile.State.Text != label)
                tile.State.Text = label;
            Color? chip = output is { Pattern: not LightingPattern.BoardColourRing } confirmed ? ToColor(confirmed.Colour) : null;
            if ((tile.Swatch.Background as SolidColorBrush)?.Color != chip)
                tile.Swatch.Background = chip is Color value ? new SolidColorBrush(value) : null;
        }

        if (lightingAvailable)
        {
            string status = lightingPlayback.HasSoftwareEffects ? "Software effects running"
                : lightingPlayback.HasBoardEffects ? "Motherboard effects active" : "MSI Mystic Light connected";
            if (RgbStatus.Text != status)
                RgbStatus.Text = status;
        }
        RefreshHomeOutputs();
    }

    private string LightingOverview()
    {
        if (lightingChecked && !lightingAvailable)
            return lightingPumpRunning || operations.ContainsKey(HardwareArea.Lighting)
                ? "Connecting…" : "Controller unavailable";
        if (confirmedLighting.Count == 0)
            return lightingAvailable ? "Connected · awaiting readback" : "Awaiting controller check";
        var states = new List<string>();
        if (lightingPlayback.HasSoftwareEffects)
            states.Add("Software effects running");
        if (confirmedLighting.Values.Any(output => output is { Pattern: not LightingPattern.Solid }))
            states.Add("Board effects active");
        if (states.Count > 0)
            return string.Join(" · ", states);
        if (confirmedLighting.Values.All(output => output is { Colour: 0 }))
            return "Off";
        return confirmedLighting.Values.Any(output => output is { Colour: > 0 }) ? "Solid lighting" : "Board output active";
    }

    private void ReportRgbError(Exception error)
    {
        lightingAvailable = false;
        lightingPlayback.Clear();
        lightingReadError = error.Message;
        RefreshLightingConnection();
        UpdateControls();
    }

    private void RefreshLightingConnection()
    {
        if (RgbStatus is null)
            return;
        RgbConnection.IsOpen = lightingReadError is not null;
        if (lightingReadError is { } message)
        {
            RgbStatus.Text = "Controller unavailable";
            RgbConnection.Title = "MSI lighting unavailable";
            RgbConnection.Message = message;
        }
        else if (!lightingAvailable)
            RgbStatus.Text = "Connecting to MSI Mystic Light…";
    }

    private async void ReadRgbClicked(object sender, RoutedEventArgs args) => await ReadRgb();

    private async Task ReadRgb()
    {
        if (!CanStart(HardwareArea.Lighting) || lightingPumpRunning)
            return;
        lightingChecked = true;
        lightingAvailable = false;
        lightingReadError = null;
        RefreshLightingConnection();
        byte[]? report = null;
        bool detected = await RunOperation(HardwareArea.Lighting, "Checking motherboard lighting",
            _ => WindowsMsiLighting.Inspect(out report), "MSI lighting controller ready", reportError: ReportRgbError);
        if (!detected || closeWhenFinished)
            return;
        lightingAvailable = true;
        foreach (string header in MsiLightingReport.HeaderNames)
            confirmedLighting[header] = MsiLightingReport.ReadOutput(report!, header);
        UpdateControls();
        if (lightingPlayback.HasWork)
            _ = PumpLighting();
    }

    private void PreviewSolidEdit()
    {
        if (PatternPicker.SelectedIndex == (int)LightingPattern.Solid &&
            !closeWhenFinished && (lightingAvailable || operations.ContainsKey(HardwareArea.Lighting)) &&
            ReadEffect() is { } effect)
        {
            lightingDrafts[lightingHeader] = effect;
            QueueLighting(LightingTargets().Select(header => (header, effect)).ToArray());
        }
    }

    private void SetRgbClicked(object sender, RoutedEventArgs args)
    {
        if (ReadEffect() is not { Pattern: not LightingPattern.Solid } effect)
            return;

        lightingDrafts[lightingHeader] = effect;
        string[] targets = LightingTargets();
        bool sync = SyncLighting.IsChecked == true;
        var zones = targets.Select(header => (Header: header,
            Effect: sync || header == lightingHeader ? effect : lightingDrafts.GetValueOrDefault(header, DefaultEffect))).ToArray();
        QueueLighting(zones);
    }

    private void TurnOffRgbClicked(object sender, RoutedEventArgs args)
    {
        string[] targets = LightingTargets();
        if (PatternPicker.SelectedIndex == (int)LightingPattern.Solid && targets.Contains(lightingHeader))
        {
            loadingLighting = true;
            HexColour.Text = "#000000";
            loadingLighting = false;
            ResetCopyStatus();
            SyncStudioPicker();
        }
        QueueSolid(targets, 0);
    }

    private void ApplyProfileColour()
    {
        if (RgbOptions() is { Zone: string header, Colour: uint colour })
            QueueSolid([header], colour);
    }

    private void QueueSolid(IEnumerable<string> targets, uint colour) =>
        QueueLighting(targets.Select(header => (header, DefaultEffect with { Primary = colour })).ToArray());

    private void QueueLighting((string Header, LightingEffect Effect)[] targets)
    {
        if (!HardwareReady)
            return;

        foreach (var (header, _) in targets)
            freezingLighting.Remove(header);
        lightingPlayback.Set(targets, lightingClock.Elapsed);
        UpdateControls();
        if (CanStart(HardwareArea.Lighting))
            _ = PumpLighting();
    }

    private readonly HashSet<string> freezingLighting = [];

    private void StopLightingEffects()
    {
        if (!lightingPlayback.HasSoftwareEffects)
            return;

        if (!closeWhenFinished)
        {
            foreach (string header in MsiLightingReport.HeaderNames)
                if (lightingPlayback.SoftwareEffectFor(header))
                    freezingLighting.Add(header);
        }
        lightingPlayback.StopSoftwareEffects();
        UpdateControls();
    }

    private async Task PumpLighting()
    {
        if (lightingPumpRunning || closeWhenFinished)
            return;

        lightingChecked = true;
        lightingPumpRunning = true;
        UpdateLightingControls();
        try
        {
            using var writer = await Task.Run(WindowsMsiLighting.OpenWriter);
            while (!closeWhenFinished && lightingPlayback.HasWork)
            {
                var frame = lightingPlayback.Frame(lightingClock.Elapsed);
                if (frame.Length > 0)
                {
                    var outputs = frame.Select(entry => entry.Output).ToArray();
                    if (await Task.Run(() => writer.TryWriteFrame(outputs)))
                    {
                        bool connected = lightingAvailable;
                        lightingAvailable = true;
                        lightingReadError = null;
                        RefreshLightingConnection();
                        foreach (var output in outputs)
                            confirmedLighting[output.Header] = output;
                        RememberLighting(lightingPlayback.Confirm(frame));
                        if (connected)
                            RefreshLightingOutput();
                        else
                            UpdateLightingControls();
                    }
                }
                RememberFrozenLighting();
                if (lightingPlayback.HasWork)
                    await Task.Delay(LightingFrameInterval);
            }
        }
        catch (Exception error)
        {
            ReportRgbError(error);
        }
        finally
        {
            RememberFrozenLighting();
            lightingPumpRunning = false;
            UpdateControls();
            FinishClose();
        }
    }

    private void RememberFrozenLighting()
    {
        if (freezingLighting.Count == 0)
            return;
        var frozen = new Dictionary<string, LightingEffect>();
        foreach (string header in freezingLighting)
            if (!LightingEffect.IsBoardPattern(lightingPlayback.PatternFor(header).GetValueOrDefault()) &&
                lightingPlayback.ColourFor(header) is uint colour)
                frozen[header] = DefaultEffect with { Primary = colour };
        freezingLighting.Clear();
        RememberLighting(frozen);
    }

    private void RememberLighting(Dictionary<string, LightingEffect> changes)
    {
        if (changes.Count == 0 || changes.All(pair => preferences.AppliedLighting.GetValueOrDefault(pair.Key) == pair.Value))
            return;

        SavePreferences(current =>
        {
            var outputs = new Dictionary<string, LightingEffect>(current.AppliedLighting);
            foreach (var (header, effect) in changes)
                outputs[header] = effect;
            return current with { AppliedLighting = outputs };
        }, clearError: false);
    }
}
