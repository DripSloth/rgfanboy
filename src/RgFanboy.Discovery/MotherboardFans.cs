using System.Diagnostics;
using System.Runtime.Versioning;
using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;

namespace RgFanboy.Discovery;

[SupportedOSPlatform("windows")]
internal sealed class MotherboardFans : IDisposable
{
    private const string TargetBoard = "MAG B850 TOMAHAWK MAX WIFI (MS-7E62)";
    private const string TargetController = "Nuvoton NCT6687D-R";
    private const int CpuFanIndex = 0;
    private const int EzConnectIndex = 3;
    private const string EzConnectLabel = "EZ-Connect Fan";

    private readonly Computer computer;
    private readonly IHardware controller;

    private MotherboardFans(Computer computer, IHardware controller)
    {
        this.computer = computer;
        this.controller = controller;
    }

    internal static MotherboardFans Open(bool includeCpu = false)
    {
        const string firmware = @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS";
        string? board = Registry.GetValue(firmware, "BaseBoardProduct", null) as string;
        if (!string.Equals(board, TargetBoard, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Motherboard fan access requires the verified MSI MS-7E62 board.");

        var computer = new Computer { IsMotherboardEnabled = true, IsCpuEnabled = includeCpu };
        try
        {
            computer.Open();
            var controllers = computer.Hardware
                .Where(device => device.HardwareType == HardwareType.Motherboard)
                .SelectMany(device => device.SubHardware)
                .Where(device => device.HardwareType == HardwareType.SuperIO && device.Name == TargetController)
                .ToArray();
            if (controllers.Length != 1)
                throw new InvalidOperationException("The expected Nuvoton controller was not detected. Check the signed PawnIO installation and run from an elevated terminal.");

            return new MotherboardFans(computer, controllers[0]);
        }
        catch
        {
            computer.Close();
            throw;
        }
    }

    internal void List()
    {
        controller.Update();
        var tachometers = controller.Sensors
            .Where(sensor => sensor.SensorType == SensorType.Fan)
            .ToDictionary(sensor => sensor.Index);

        Console.WriteLine($"{TargetBoard} / {controller.Name}");
        Console.WriteLine($"{"Channel",-20} {"PWM",-28} {"Reading",-29} Manual hold");
        foreach (var pwm in controller.Sensors.Where(sensor => sensor.SensorType == SensorType.Control).OrderBy(sensor => sensor.Index))
        {
            string label = IsEzConnect(pwm) ? "ez-conn" : $"index-{pwm.Index}";
            var sample = new FanSample(pwm.Value, tachometers.GetValueOrDefault(pwm.Index)?.Value);
            Console.WriteLine($"{label,-20} {pwm.Name,-28} {sample,-29} {(IsEzConnect(pwm) ? "supported" : "telemetry only")}");
        }
    }

    internal IManualFanChannel OpenEzConnect()
    {
        controller.Update();
        ISensor? pwm = controller.Sensors.SingleOrDefault(sensor => sensor.SensorType == SensorType.Control && IsEzConnect(sensor));
        ISensor? tachometer = controller.Sensors.SingleOrDefault(sensor => sensor.SensorType == SensorType.Fan && IsEzConnect(sensor));
        if (pwm?.Control is not IControl control || tachometer is null)
            throw new InvalidOperationException("The verified EZ-Connect control and tachometer pair was not found.");

        return new EzConnectChannel(controller, pwm, tachometer, control);
    }

    internal Func<float?> OpenCpuTemperature()
    {
        var cpu = computer.Hardware.SingleOrDefault(device => device.HardwareType == HardwareType.Cpu);
        if (cpu is null || !cpu.Name.Contains("AMD Ryzen 7 7800X3D", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Curve control requires the verified Ryzen 7 7800X3D temperature source.");

        cpu.Update();
        var sensor = cpu.Sensors.SingleOrDefault(item =>
            item.SensorType == SensorType.Temperature && item.Name == "Core (Tctl/Tdie)");
        if (sensor is null)
            throw new InvalidOperationException("The Ryzen package temperature sensor was not detected.");

        return ReadFreshTemperature;

        float? ReadFreshTemperature()
        {
            long start = Stopwatch.GetTimestamp();
            sensor.ClearValues();
            // The pinned library records one history point per four successful sensor updates.
            for (int read = 0; read < 4; read++)
                cpu.Update();

            return Stopwatch.GetElapsedTime(start) <= TimeSpan.FromSeconds(1) && sensor.Values.Any()
                ? sensor.Value
                : null;
        }
    }

    internal Func<float?> OpenCpuFanRpm()
    {
        controller.Update();
        var tachometer = controller.Sensors.SingleOrDefault(sensor =>
            sensor.SensorType == SensorType.Fan && sensor.Index == CpuFanIndex && sensor.Name == "CPU Fan");
        if (tachometer is null)
            throw new InvalidOperationException("The motherboard CPU Fan tachometer was not detected.");

        return () =>
        {
            controller.Update();
            return tachometer.Value;
        };
    }

    public void Dispose() => computer.Close();

    private static bool IsEzConnect(ISensor sensor) => sensor.Index == EzConnectIndex && sensor.Name == EzConnectLabel;

    private sealed class EzConnectChannel(IHardware controller, ISensor pwm, ISensor tachometer, IControl control) : IManualFanChannel
    {
        public FanSample Read()
        {
            controller.Update();
            return new FanSample(pwm.Value, tachometer.Value);
        }

        public void SetDuty(int percent) => control.SetSoftware(percent);

        public void Restore() => control.SetDefault();
    }
}
