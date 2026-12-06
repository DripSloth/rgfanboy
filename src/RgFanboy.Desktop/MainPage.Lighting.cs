using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RGfanboy.Discovery;
using Windows.UI;

namespace RGfanboy_Desktop;

public sealed partial class MainPage
{
    private static readonly (string Name, string Hex)[] LightingPresets =
    [
        ("Ice blue", "#408BFF"), ("Teal", "#12C9BD"), ("Violet", "#B45CFF"), ("Rose", "#FF4488"),
        ("Red", "#FF2424"), ("Amber", "#FFA52C"), ("Warm white", "#FFD9AD"), ("White", "#FFFFFF")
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
    {
        const double breakpoint = 540;
        bool wide = args.NewSize.Width >= breakpoint;
        ArrangeColumns(LightingLayout, LightingControlsPanel, args.NewSize.Width, breakpoint);
        Grid.SetRow(LightingControlsPanel, 0);
        Grid.SetRow(LightingEditor, wide ? 0 : 1);
    }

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
        loadingLighting = false;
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
            var sample = new Border
            {
                Background = new SolidColorBrush(ToColor(parsed.Colour)),
                Height = 9,
                CornerRadius = new CornerRadius(3)
            };
            var label = new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap };
            var content = new StackPanel { Spacing = 5 };
            content.Children.Add(sample);
            content.Children.Add(label);
            var button = new Button
            {
                Content = content,
                Padding = new Thickness(9, 7, 9, 7),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            AutomationProperties.SetName(button, $"Use {name} {parsed.ColourText}");
            button.Click += (_, _) =>
            {
                if (SwatchInput == HexColour && RgbOptions()?.Colour == parsed.Colour)
                    PreviewSolidColour(parsed.Colour);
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

    private static int SwatchColumns(double width) => width >= 396 ? 4 : width >= 294 ? 3 : 2;

    private void SwatchesResized(object sender, SizeChangedEventArgs args)
    {
        var grid = (Grid)sender;
        int columns = SwatchColumns(args.NewSize.Width);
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
    private void LightingHexChanged(object sender, TextChangedEventArgs args)
    {
        if (!lightingUiReady || loadingLighting)
            return;
        if (sender is TextBox editor && editor == HexColour && RgbOptions() is { Colour: uint colour })
            PreviewSolidColour(colour);
        UpdateLightingControls();
    }
    private void LightingTargetsChanged(object sender, RoutedEventArgs args) => UpdateLightingControls();

    private void PrimaryPickerOpening(object sender, object args) => PreparePicker(PrimaryPicker, HexColour);
    private void SecondaryPickerOpening(object sender, object args) => PreparePicker(SecondaryPicker, SecondaryHexColour);

    private void PreparePicker(ColorPicker picker, TextBox input)
    {
        loadingLighting = true;
        if (ParseColour(input.Text) is { Colour: uint colour })
            picker.Color = ToColor(colour);
        loadingLighting = false;
    }

    private void PrimaryPickerChanged(ColorPicker sender, ColorChangedEventArgs args) => PickColour(HexColour, args.NewColor);
    private void SecondaryPickerChanged(ColorPicker sender, ColorChangedEventArgs args) => PickColour(SecondaryHexColour, args.NewColor);

    private void PickColour(TextBox? input, Color colour)
    {
        if (lightingUiReady && !loadingLighting && input is not null)
            input.Text = $"#{colour.R:X2}{colour.G:X2}{colour.B:X2}";
    }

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
        if (!Enum.IsDefined(pattern) || (pattern != LightingPattern.BoardColourRing && primary is null) ||
            (pattern is LightingPattern.Crossfade or LightingPattern.Alternate && secondary is null) ||
            (board && BoardSpeedPicker.SelectedIndex is < 0 or > 2) ||
            (!board && pattern != LightingPattern.Solid && !IsWholeNumber(EffectPeriod.Value, 2, 60)))
            return null;
        return new(pattern, pattern == LightingPattern.BoardColourRing ? 0 : primary!.Colour,
            secondary?.Colour ?? DefaultEffect.Secondary, board || pattern == LightingPattern.Solid ? 6 : (int)EffectPeriod.Value,
            board ? (LightingSpeed)BoardSpeedPicker.SelectedIndex : LightingSpeed.Medium);
    }

    private void UpdateLightingControls()
    {
        if (!lightingUiReady || loadingLighting)
            return;

        var pattern = (LightingPattern)PatternPicker.SelectedIndex;
        bool animated = pattern != LightingPattern.Solid;
        bool board = LightingEffect.IsBoardPattern(pattern);
        bool dualColour = pattern is LightingPattern.Crossfade or LightingPattern.Alternate;
        bool editable = HardwareReady;
        bool canWrite = editable && (lightingAvailable || !CanStart(HardwareArea.Lighting));
        string[] targets = LightingTargets();
        bool grouped = lightingTiles.Values.Any(tile => tile.Include.IsChecked == true);

        ReadRgbButton.IsEnabled = editable && !lightingPumpRunning && CanStart(HardwareArea.Lighting);
        ReadRgbButton.Visibility = lightingAvailable ? Visibility.Collapsed : Visibility.Visible;
        LightingEditor.IsHitTestVisible = LightingControlsPanel.IsHitTestVisible = editable;
        EffectPeriod.Visibility = animated && !board ? Visibility.Visible : Visibility.Collapsed;
        BoardSpeedPicker.Visibility = board ? Visibility.Visible : Visibility.Collapsed;
        SecondaryColourRow.Visibility = SwatchTarget.Visibility = dualColour ? Visibility.Visible : Visibility.Collapsed;
        HexColour.Header = dualColour ? "Primary hex" : "Hex colour";
        if (!dualColour)
            SwatchTarget.SelectedIndex = 0;
        SyncLighting.Visibility = grouped && animated ? Visibility.Visible : Visibility.Collapsed;
        SetRgbButton.Visibility = animated ? Visibility.Visible : Visibility.Collapsed;
        SetRgbButton.IsEnabled = canWrite && ReadEffect() is not null;
        TurnOffRgbButton.IsEnabled = canWrite;
        LightingTargetSummary.Text = string.Join(" · ", targets.Select(header =>
            preferences.LightingNames.TryGetValue(header, out string? name) ? $"{name} ({header})" : header));
        LightingApplyHint.Text = animated ? "Apply effect to send your changes." : "Complete colours update these headers live.";
        LightingPlaybackHint.Visibility = animated ? Visibility.Visible : Visibility.Collapsed;
        LightingPlaybackHint.Text = pattern switch
        {
            LightingPattern.BoardColourRing => "The motherboard plays its own rainbow palette while powered.",
            LightingPattern.BoardBreathing => "The motherboard plays this effect while powered.",
            _ when serviceLease is not null => "RGfanboy plays this effect in the desktop or Windows service.",
            _ => "RGfanboy plays this effect while running, including in the tray."
        };
        AutomationProperties.SetName(TurnOffRgbButton, $"Turn off {string.Join(", ", targets)}");

        var primary = RgbOptions();
        var secondary = ParseColour(SecondaryHexColour.Text);
        PrimarySample.Background = primary is { Colour: uint primaryColour } ? new SolidColorBrush(ToColor(primaryColour)) : null;
        SecondarySample.Background = secondary is { Colour: uint secondaryColour } ? new SolidColorBrush(ToColor(secondaryColour)) : null;
        bool valid = ReadEffect() is not null;
        LightingInputState.Text = board ? "Enter a six-digit hex colour and select a speed." : "Enter a six-digit hex colour and a whole cycle time.";
        LightingInputState.Visibility = valid ? Visibility.Collapsed : Visibility.Visible;
        RefreshLightingOutput();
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

    private void PreviewSolidColour(uint colour)
    {
        if (PatternPicker.SelectedIndex == (int)LightingPattern.Solid &&
            !closeWhenFinished && (lightingAvailable || operations.ContainsKey(HardwareArea.Lighting)))
            QueueSolid(LightingTargets(), colour);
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
