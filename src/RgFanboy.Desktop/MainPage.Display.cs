using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RGfanboy.Discovery;

namespace RGfanboy_Desktop;

public sealed partial class MainPage
{
    private static readonly DisplayLayout[] DisplayPresets = [DisplayLayout.Gpu, DisplayLayout.Cpu, DisplayLayout.Cooler];
    private bool changingDisplayLayout;

    private void DisplayLayoutResized(object sender, SizeChangedEventArgs args) =>
        ArrangeColumns(DisplayLayoutGrid, DisplayDetails, args.NewSize.Width, 670);

    private void LoadDisplayPreference()
    {
        int preset = displayPreference == ProfileDisplaySource.PawnIo ? 1 : 0;
        SetDisplayLayout(preset);
        DisplayAlternatePicker.SelectedIndex = 0;
        DisplayInterval.Value = 10;
        UpdateDisplayControls();
    }

    private void LoadRememberedDisplay(DisplayProgram program)
    {
        int preset = Array.IndexOf(DisplayPresets, program.First);
        SetDisplayLayout(program.First, preset < 0 ? 3 : preset);
        DisplayAlternatePicker.SelectedIndex = program.Alternate is { } alternate
            ? Array.IndexOf(DisplayPresets, alternate with { Fahrenheit = false, TemperatureBar = true }) + 1 : 0;
        DisplayInterval.Value = program.Alternate is null ? 10 : program.IntervalSeconds;
        UpdateDisplayControls();
    }

    private void SetDisplayLayout(int preset) => SetDisplayLayout(DisplayPresets[preset], preset);

    private void SetDisplayLayout(DisplayLayout layout, int preset)
    {
        changingDisplayLayout = true;
        DisplayPreset.SelectedIndex = preset;
        DisplayTemperaturePicker.SelectedIndex = (int)layout.Temperature;
        DisplayFanPicker.SelectedIndex = (int)layout.Tachometer;
        DisplayRingPicker.SelectedIndex = (int)layout.Ring;
        DisplayUnitsPicker.SelectedIndex = layout.Fahrenheit ? 1 : 0;
        DisplayBar.IsChecked = layout.TemperatureBar;
        changingDisplayLayout = false;
    }

    private void DisplayPresetChanged(object sender, SelectionChangedEventArgs args)
    {
        if (DisplayAccessButton is null || changingDisplayLayout)
            return;
        if (DisplayPreset.SelectedIndex is >= 0 and < 3)
            SetDisplayLayout(DisplayPreset.SelectedIndex);
        UpdateDisplayControls();
    }

    private void DisplayElementChanged(object sender, SelectionChangedEventArgs args) => MarkCustomDisplay();
    private void DisplayOptionChanged(object sender, RoutedEventArgs args) => MarkCustomDisplay();
    private void DisplayRotationChanged(object sender, SelectionChangedEventArgs args) => UpdateDisplayControls();
    private void DisplayIntervalChanged(NumberBox sender, NumberBoxValueChangedEventArgs args) => UpdateDisplayControls();

    private void MarkCustomDisplay()
    {
        if (DisplayAccessButton is null || changingDisplayLayout)
            return;
        DisplayPreset.SelectedIndex = 3;
        UpdateDisplayControls();
    }

    private DisplayLayout SelectedLayout =>
        new((DisplayTemperature)DisplayTemperaturePicker.SelectedIndex,
            (DisplayTachometer)DisplayFanPicker.SelectedIndex,
            (DisplayRing)DisplayRingPicker.SelectedIndex,
            DisplayUnitsPicker.SelectedIndex == 1, DisplayBar.IsChecked == true);

    private ProfileDisplaySource SelectedDisplaySource => DisplayView is null ? displayPreference :
        SelectedLayout.NeedsBoard ? ProfileDisplaySource.PawnIo : ProfileDisplaySource.Gpu;

    private DisplayProgram? ReadDisplayProgram()
    {
        var first = SelectedLayout;
        int index = DisplayAlternatePicker.SelectedIndex - 1;
        if (index < 0)
            return new(first, null, 0);
        if (!IsWholeNumber(DisplayInterval.Value, 4, 600))
            return null;
        var second = DisplayPresets[index] with { Fahrenheit = first.Fahrenheit, TemperatureBar = first.TemperatureBar };
        return new(first, second, (int)DisplayInterval.Value);
    }

    private bool CanStartDesktopDisplay() =>
        DisplayAccessButton is null ? CanStartDisplay(displayPreference) :
        ReadDisplayProgram() is { } program && (!program.NeedsBoard || HasMotherboardAccess) && CanStart(HardwareArea.Display);

    private void UpdateDisplayControls()
    {
        if (DisplayAccessButton is null || changingDisplayLayout)
            return;
        var program = ReadDisplayProgram();
        bool idle = CanStart(HardwareArea.Display);
        DisplayPreset.IsEnabled = DisplayTemperaturePicker.IsEnabled = DisplayFanPicker.IsEnabled =
            DisplayRingPicker.IsEnabled = DisplayUnitsPicker.IsEnabled = DisplayBar.IsEnabled =
            DisplayAlternatePicker.IsEnabled = ReadDisplayButton.IsEnabled = idle;
        DisplayInterval.IsEnabled = idle && DisplayAlternatePicker.SelectedIndex > 0;
        StartDisplayButton.IsEnabled = CanStartDesktopDisplay();
        DisplayAccessButton.Visibility = program?.NeedsBoard == true && !pawnIoInstalled ? Visibility.Visible : Visibility.Collapsed;
        DisplaySourceInfo.Text = program switch
        {
            null => "Enter a whole interval from 4–600 seconds.",
            { NeedsBoard: true } when !HasMotherboardAccess => "This layout needs the signed PawnIO driver and administrator access.",
            { Alternate: not null } => "Layouts switch on the next two-second update. Both use the selected units and bar setting.",
            _ => "The display updates every two seconds."
        };
        QueueMonitorRefresh();
    }

    private async void ReadDisplayClicked(object sender, RoutedEventArgs args)
    {
        if (!CanStart(HardwareArea.Display))
            return;
        SetDisplayStatus("Checking the USB display…");
        bool checkedDisplay = await RunOperation(HardwareArea.Display, "Checking Cooler Master display", _ =>
        {
            var info = WindowsAioDisplay.Inspect();
            Post(() => SetDisplayStatus(info.SupportsWrites ? "Idle · USB detected" : "USB writes unavailable",
                $"2516:0234 · device version {info.Version:X4} · {info.OutputLength}-byte output report" +
                (info.SupportsWrites ? " · supported" : " · writes unavailable")));
        }, "USB display checked");
        if (!checkedDisplay)
            SetDisplayStatus("USB display unavailable");
    }

    private async void StartDisplayClicked(object sender, RoutedEventArgs args) => await StartDisplay();

    private async Task StartDisplay()
    {
        if (!CanStartDesktopDisplay() || ReadDisplayProgram() is not { } program)
            return;
        bool remembered = false;
        sendingDisplay = true;
        sentFrame = null;
        SetDisplayStatus("Starting display…");
        bool streamed = await RunOperation(HardwareArea.Display, "Sending display telemetry", token =>
            DisplayCommands.Stream(program, monitor.OpenBoard, OpenGpu,
                () => { },
                (layout, frame) => Post(() =>
                {
                    if (!remembered && CanStopArea(HardwareArea.Display))
                    {
                        remembered = true;
                        if (!preferences.ResumeDisplay || preferences.Display != program)
                            SavePreferences(current => current with { Display = program, ResumeDisplay = true }, clearError: false);
                    }
                    sentFrame = (layout, frame, DateTime.Now, System.Diagnostics.Stopwatch.GetTimestamp());
                    if (CanStopArea(HardwareArea.Display))
                        SetDisplayStatus(program.Alternate is null ? "Sending live telemetry" : "Rotating layouts");
                    QueueMonitorRefresh();
                }), token),
            "Display telemetry stopped", "Stopping display updates…");
        sendingDisplay = false;
        SetDisplayStatus(streamed ? "Idle" : "Telemetry ended on error",
            streamed ? "Idle · the screen blanks after updates stop." : null);
        QueueMonitorRefresh();
    }

    private void StopDisplay()
    {
        if (!closeWhenFinished && preferences.ResumeDisplay)
            SavePreferences(current => current with { ResumeDisplay = false }, clearError: false);
        if (CanStopArea(HardwareArea.Display))
            SetDisplayStatus("Stopping display…");
        Stop(HardwareArea.Display);
    }
}
