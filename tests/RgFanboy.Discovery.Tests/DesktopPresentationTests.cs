using RGfanboy.Discovery;
using RGfanboy_Desktop;

internal static class DesktopPresentationTests
{
    internal static void Run()
    {
        var active = FanCurve.Create([new(30, 40), new(50, 75), new(70, 95)]);
        var moved = CurvePointEdit.Drag(active, 1, 54.125, 82);
        Check(moved == new FanCurve.Point(54.12, 82), "Dragging preserves fractional temperature and whole duty");
        var bounded = CurvePointEdit.Drag(active, 1, 80, 20)!;
        Check(bounded.TemperatureC < 70 && bounded.DutyPercent == 40, "Dragging respects neighbouring points");
        var draft = FanCurve.Create([active.Points[0], moved!, active.Points[2]]);
        Check(active.Points[1].TemperatureC == 50 && draft.Points[1].TemperatureC == 54.12,
            "Draft edits leave the started curve unchanged");

        Check(DashboardReadings.Format(0, "RPM", TimeSpan.Zero) == "0 RPM", "A stopped fan has a valid zero reading");
        Check(DashboardReadings.Format(null, "RPM", TimeSpan.Zero) == "Unavailable", "A missing sensor has no RPM");
        Check(DashboardReadings.Format(0, "RPM", DashboardReadings.StaleAfter) == "Stale", "Old zero readings are stale");

        var gpu = new GpuReading("Radeon RX 7800 XT", 46, 55, 0, 45);
        var layout = DisplayLayout.Gpu with { Fahrenheit = true, Ring = DisplayRing.GpuUsage };
        var preview = DisplayPreviewReadings.FromLayout(layout, null, 20, 4200, gpu, []);
        var frame = layout.CreateFrame(20, 4200, null, gpu, []);
        Check(preview.Temperature == frame.DisplayTemperature && preview.Rpm == 0 &&
            preview.Ring == frame.DisplayRingSegments && preview.Bar == frame.DisplayBarSegments,
            "The display preview follows the USB frame's units, zero RPM and segment counts");
        var program = new DisplayProgram(layout, DisplayLayout.Cooler, 4);
        var alternate = DisplayPreviewReadings.FromLayout(program.At(TimeSpan.FromSeconds(4)), 51, 20, 4200, null, []);
        Check(alternate.Temperature == 51 && alternate.Rpm is null && alternate.Bar == 5 && alternate.Ring == 10,
            "Rotation changes sources and shows missing RPM without hiding other values");

        var output = new List<FanOutputUpdate>();
        var fan = new TestFan(58, 1061) { RestoreLagReads = 3 };
        ManualFanHold.Run(fan, 90, TimeSpan.FromSeconds(3), _ => { },
            _ => Check(output[^1].Phase == FanOutputPhase.Restoring, "Restoration stays pending during the check"),
            output.Add);
        Check(output.Select(update => update.Phase).SequenceEqual([FanOutputPhase.Boost, FanOutputPhase.Restoring, FanOutputPhase.Restored])
            && output[^1].Fan == new FanSample(58, 1061), "A delayed BIOS handoff is confirmed by measured duty and RPM");

        output.Clear();
        var stalled = new TestFan(58, 1061) { FailRestore = true };
        try
        {
            FanCurveSession.Run(active, stalled, () => 76, 1, _ => { }, _ => { }, _ => { }, output: output.Add);
            throw new Exception("A failed BIOS handoff should raise an error.");
        }
        catch (InvalidOperationException)
        {
            Check(output.Select(update => update.Phase).SequenceEqual([FanOutputPhase.Curve, FanOutputPhase.Restoring]),
                "A failed BIOS handoff never emits confirmation");
        }

        byte[] rgb = new byte[761];
        rgb[0] = MsiLightingReport.Id;
        var lighting = new MsiLightingOutput("JAF", 0x123456, LightingPattern.BoardBreathing, LightingSpeed.Fast);
        var report = MsiLightingReport.WithOutputs(rgb, [lighting]);
        Check(MsiLightingReport.ReadOutput(report, "JAF") == lighting &&
            MsiLightingReport.ReadOutput(report, "JARGB 3") is { Colour: 0 },
            "Lighting readback distinguishes the confirmed board effect from an off header");

        Console.WriteLine("12 desktop presentation and simulated hardware scenarios passed.");
    }

    private static void Check(bool condition, string description)
    {
        if (!condition)
            throw new InvalidOperationException($"Desktop check failed: {description}");
    }
}
