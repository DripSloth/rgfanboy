# RGfanBoy

RgFanboy is a Windows 11 desktop hardware-control project. The WinUI app brings monitoring, EZ-Connect fan control, motherboard lighting and Cooler Master display telemetry into one window. The command-line tools remain available. See the [development roadmap](docs/roadmap.md).

## Run the desktop app

Use the x64 .NET 10 SDK on Windows 11. Build from the repository root in PowerShell.

```powershell
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet) { $dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe' }
& $dotnet build .\src\RgFanboy.Desktop --configuration Release
if ($LASTEXITCODE -eq 0) {
    & .\src\RgFanboy.Desktop\bin\Release\net10.0-windows10.0.26100.0\win-x64\RgFanboy.Desktop.exe
}
```

The window follows Windows' light, dark or high-contrast theme. It takes a sensor snapshot on launch. **Start monitoring** refreshes readings and plots recent temperatures until you press **Stop**.

- **Cooling** opens, edits and saves the same JSON curves as the CLI. Use **Open as administrator** for a separate elevated window when you need PawnIO fan readings, a timed boost or a curve session. **Stop** and window close wait for the backend to finish restoring BIOS control.
- **Lighting** reads the local OpenRGB controller and applies a colour to one configured header. Configure LED counts in OpenRGB before applying colours.
- **AIO display** checks the USB interface and streams the selected telemetry source until **Stop**. GPU telemetry and HWiNFO mode can run in the standard window. Direct motherboard telemetry uses the administrator window.
- **Profiles** saves the current fan curve, selected lighting header and colour, and AIO source. **Load settings** fills in the controls. **Run routine** also performs the single action saved with the profile.

Choose **Use selected at launch** to load a profile and run its routine whenever RgFanboy opens. **Clear startup profile** restores the default sensor snapshot. A routine that uses PawnIO requires an administrator session. **Open as administrator** loads the startup settings and waits for an explicit hardware command.

In the standard-user window, **Hide to tray** keeps an active session running in the background. The monitor keeps sampling and redraws its recent history when you return to it. Use the notification-area icon to show the window, stop the active operation or exit. Closing the window requests shutdown and waits for any active fan restoration.

Profiles are stored in `%LOCALAPPDATA%\RgFanboy\Profiles` and the startup preference in `%LOCALAPPDATA%\RgFanboy\startup.json`.

If the Windows SDK resource compiler reports `PRI210` when building on a different drive from the temp directory, point `TEMP` and `TMP` at a writable directory on the repository drive for that build shell.

## Run discovery

Use the x64 .NET 10 SDK on Windows 11. Run these commands from the repository root in PowerShell.

```powershell
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet) { $dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe' }

& $dotnet run --configuration Release --project .\src\RgFanboy.Discovery -- usb
& $dotnet run --configuration Release --project .\src\RgFanboy.Discovery -- sensors
& $dotnet run --configuration Release --project .\src\RgFanboy.Discovery -- sensors --watch
```

- `usb` lists present USB IDs, driver services and device descriptions through Windows Plug and Play. The output omits USB instance identifiers.
- `sensors` takes a single snapshot of GPU edge and hotspot temperatures and fan RPM through the installed AMD graphics driver. It reports unsupported or unreadable metrics as `unavailable`. A supported reading of `0 RPM` is displayed as zero.
- `sensors --watch` prints time-stamped GPU readings about every two seconds. Press Ctrl+C to stop, or use `sensors --watch --count 10` for ten samples.

Monitoring runs in the foreground for the duration of the command. Discovery uses Windows metadata and installed AMD telemetry. The BIOS retains control of the motherboard fans.

## CPU temperature and motherboard fan RPM

Start [HWiNFO64 Portable](https://www.hwinfo.com/download/) in **Sensors-only** mode, enable **Shared Memory Support** in its settings, and keep its sensor monitor running. RgFanboy reads the export for the Ryzen 7 7800X3D and MSI MS-7E62 target configuration.

```powershell
& $dotnet run --configuration Release --project .\src\RgFanboy.Discovery -- sensors --hwinfo
& $dotnet run --configuration Release --project .\src\RgFanboy.Discovery -- sensors --hwinfo --watch --count 4
```

HWiNFO runs separately and provides the hardware readings. The CLI opens the export read-only and checks its timestamp. If HWiNFO stops publishing, the CLI reports that the readings are unavailable. The free edition limits shared-memory support to 12 hours per activation. [HWiNFO licensing](https://www.hwinfo.com/licenses/)

## Motherboard fan detection and manual control

On the MSI MS-7E62, run these commands from an elevated PowerShell with the official signed [PawnIO driver](https://pawnio.eu/) installed. Close HWiNFO and other fan utilities before applying an override.

```powershell
& $dotnet run --configuration Release --project .\src\RgFanboy.Discovery -- fans list
& $dotnet run --configuration Release --project .\src\RgFanboy.Discovery -- fans set ez-conn 100 --seconds 8
```

`fans list` reports the controller's PWM duty and any available tachometer reading for each channel. `fans set` holds the EZ-Connect case-fan output at the requested duty for 3–30 seconds. It requires a running fan and a request at least 10 percentage points above the measured baseline. The app requests the original controller settings on completion, Ctrl+C or a handled error, then checks duty and RPM for up to a minute while the BIOS ramps the fan down. A forced termination or system failure can interrupt restoration.

## Custom fan curves

Edit a copy of the [example curve](docs/ez-conn.curve.json). Supply 2–16 points with strictly increasing `temperatureC` values and nondecreasing integer `dutyPercent` values from 0–100. The CLI interpolates between points and rounds duty up.

```powershell
& $dotnet run --configuration Release --project .\src\RgFanboy.Discovery -- fans curve check .\docs\ez-conn.curve.json
& $dotnet run --configuration Release --project .\src\RgFanboy.Discovery -- fans curve ez-conn .\docs\ez-conn.curve.json --count 6
```

The check command validates the JSON without elevation. Run curve control from an elevated terminal with the same driver and fan-tool requirements as manual control. It reads the Ryzen package temperature directly and samples about every two seconds. Omit `--count` to run in the foreground until Ctrl+C.

- Normal control starts when curve demand is at least 10 percentage points above measured firmware duty. Active boosts ignore increases smaller than three points.
- Falling demand hands control back to the BIOS after three consecutive samples at least five points below the held duty. A later boost starts from a fresh firmware reading.
- At 80 °C the app requests 100% duty on EZ-Connect. The thermal threshold resets at 75 °C and regular curve hysteresis then applies.
- Missing or implausible CPU data, loss of duty or RPM feedback, or unconfirmed duty readback ends the run. When an override is active, completion, Ctrl+C and handled failures request restoration and check the measured duty and RPM. Forced termination, a driver hang or system failure can interrupt that handoff.

## Motherboard ARGB

Extract [OpenRGB 1.1 for Windows x64 (portable)](https://openrgb.org/releases.html) to a folder of your choice. From that folder, start OpenRGB as a standard user with its SDK server bound to loopback. Keep this instance open while running the RGB commands.

```powershell
.\OpenRGB.exe --gui --server --server-host 127.0.0.1 --server-port 6742 --noautoconnect
```

Use OpenRGB as the active lighting controller during testing. In OpenRGB, select **MSI MYSTIC LIGHT**, choose **Direct** mode and use **Edit Zone** to set the LED count for each connected header. Keep the factory zone names. Use the actual wired LED count for each header, accounting for whether splitters mirror the signal or LEDs are wired in series. Save a profile of the configured lighting before experimenting so you can reload it later. [OpenRGB zone sizing guide](https://openrgb.org/resize.html)

From the repository root, run:

```powershell
& $dotnet run --configuration Release --project .\src\RgFanboy.Discovery -- rgb list
& $dotnet run --configuration Release --project .\src\RgFanboy.Discovery -- rgb set JAF 204080
```

- `rgb list` reports the configured LED counts for `JAF` and `JARGB 1` through `JARGB 3`. OpenRGB requires the count to be configured manually.
- `rgb set` applies one solid colour to a configured zone in Direct mode. Supply six hex digits in red, green and blue order. Quote zone names containing spaces, such as `"JARGB 1"`.
- RgFanboy checks the returned OpenRGB colour state. To restore your preferred lighting, reload its OpenRGB profile. For an originally dark zone, send `000000` before resetting the LED count. The test PC's case fans retained their last colour after the temporary count was reset. The MSI driver can resend its cached data for other headers during a zone update.

OpenRGB is a separate optional application. Its MSI HID controller worked without elevation on the test PC. JAF changes the three side fans, the rear fan and the case light strip together. JARGB 3 changes the three radiator fans and the ring around the AIO display together. The full LED counts and remaining physical groups are tracked in the [project brief](docs/project-brief.md#motherboard-lighting).

## Cooler Master AIO display

```powershell
& $dotnet run --configuration Release --project .\src\RgFanboy.Discovery -- display info
& $dotnet run --configuration Release --project .\src\RgFanboy.Discovery -- display watch --count 5
& $dotnet run --configuration Release --project .\src\RgFanboy.Discovery -- display watch --gpu --count 5
```

`display info` reads the USB HID identity and report lengths. The write path targets `MLQ-Core-Nex-Digital-WH` (`2516:0234`, device version `0x1003`). Close MasterCTRL before running `display watch` so RgFanboy can open the display exclusively.

For direct motherboard readings on the target PC, run `display watch` from an elevated terminal with PawnIO installed. Add `--hwinfo` to use the HWiNFO shared-memory export instead. The display gets CPU package temperature, CPU load, the Windows-reported clock and CPU fan RPM about every two seconds. In `--gpu` mode, the Radeon RX 7800 XT provides edge temperature and fan RPM through ADLX. That mode runs as a standard user. Omit `--count` to run until Ctrl+C.

The display commands send telemetry to the segmented screen through USB. On the test unit, the screen went blank after updates stopped. The pump and fan speeds are controlled through their motherboard headers. The physical RGB ring is on the motherboard ARGB group, described above.

## Verify the build

Run the hardware-independent checks with the same SDK.

```powershell
& $dotnet run --configuration Release --project .\tests\RgFanboy.Discovery.Tests
```

See the [project brief](docs/project-brief.md) for the target PC findings and remaining checks.
