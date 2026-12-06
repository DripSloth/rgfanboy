using System.Diagnostics;
using System.Runtime.Versioning;
using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;

namespace RGfanboy.Discovery;

internal sealed record FanHeaderReading(int Index, string Name, FanSample Sample);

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
    // Each driver access is serialised. The fan session never holds this lock
    // while waiting for a sample or for BIOS duty restoration.
    private readonly object access = new();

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

    internal static bool PawnIoInstalled
    {
        get
        {
            using var service = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO");
            return service is not null;
        }
    }

    internal void List(Action<string> report)
    {
        var readings = ReadHeaders();
        report($"{TargetBoard} / {controller.Name}");
        report($"{"Channel",-20} {"PWM",-28} {"Reading",-29} Manual hold");
        foreach (var header in readings)
        {
            bool ezConnect = header.Index == EzConnectIndex && header.Name == EzConnectLabel;
            string label = ezConnect ? "ez-conn" : $"index-{header.Index}";
            report($"{label,-20} {header.Name,-28} {header.Sample,-29} {(ezConnect ? "supported" : "telemetry only")}");
        }
    }

    internal FanHeaderReading[] ReadHeaders()
    {
        lock (access)
        {
            controller.Update();
            var sensors = controller.Sensors;
            var fans = sensors.Where(sensor => sensor.SensorType == SensorType.Fan).ToDictionary(sensor => sensor.Index);
            var controls = sensors.Where(sensor => sensor.SensorType == SensorType.Control).ToDictionary(sensor => sensor.Index);

            return controls.Keys.Union(fans.Keys).Order().Select(index =>
            {
                var pwm = controls.GetValueOrDefault(index);
                var tachometer = fans.GetValueOrDefault(index);
                return new FanHeaderReading(index, pwm?.Name ?? tachometer!.Name, new FanSample(pwm?.Value, tachometer?.Value));
            }).ToArray();
        }
    }

    internal IManualFanChannel OpenEzConnect()
    {
        lock (access)
            return OpenEzConnectCore();
    }

    private IManualFanChannel OpenEzConnectCore()
    {
        controller.Update();
        ISensor? pwm = controller.Sensors.SingleOrDefault(sensor => sensor.SensorType == SensorType.Control && IsEzConnect(sensor));
        ISensor? tachometer = controller.Sensors.SingleOrDefault(sensor => sensor.SensorType == SensorType.Fan && IsEzConnect(sensor));
        if (pwm?.Control is not IControl control || tachometer is null)
            throw new InvalidOperationException("The verified EZ-Connect control and tachometer pair was not found.");

        return new EzConnectChannel(access, controller, pwm, tachometer, control);
    }

    internal Func<float?> OpenCpuTemperature()
    {
        lock (access)
            return OpenCpuTemperatureCore();
    }

    private Func<float?> OpenCpuTemperatureCore()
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
            lock (access)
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
    }

    internal Func<float?> OpenCpuFanRpm()
    {
        lock (access)
            return OpenCpuFanRpmCore();
    }

    private Func<float?> OpenCpuFanRpmCore()
    {
        controller.Update();
        var tachometer = controller.Sensors.SingleOrDefault(sensor =>
            sensor.SensorType == SensorType.Fan && sensor.Index == CpuFanIndex && sensor.Name == "CPU Fan");
        if (tachometer is null)
            throw new InvalidOperationException("The motherboard CPU Fan tachometer was not detected.");

        return () =>
        {
            lock (access)
            {
                controller.Update();
                return tachometer.Value;
            }
        };
    }

    public void Dispose()
    {
        lock (access)
            computer.Close();
    }

    private static bool IsEzConnect(ISensor sensor) => sensor.Index == EzConnectIndex && sensor.Name == EzConnectLabel;

    private sealed class EzConnectChannel(object access, IHardware controller, ISensor pwm, ISensor tachometer, IControl control) : IManualFanChannel
    {
        public FanSample Read()
        {
            lock (access)
            {
                controller.Update();
                return new FanSample(pwm.Value, tachometer.Value);
            }
        }

        public void SetDuty(int percent)
        {
            lock (access)
                control.SetSoftware(percent);
        }

        public void Restore()
        {
            lock (access)
                control.SetDefault();
        }
    }
}
