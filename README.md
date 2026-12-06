# RGfanboy

RGfanboy is a Windows 11 x64 desktop app for system monitoring, case fan control, MSI motherboard lighting and Cooler Master Core Nex Digital display telemetry.

| Feature | Runtime dependency |
| --- | --- |
| CPU package temperature, motherboard tachometers and fan control | Install the [official signed PawnIO driver](https://pawnio.eu/) once. RGfanboy uses its bundled LibreHardwareMonitorLib to talk to the board. The desktop executable requests administrator access through UAC. |
| CPU usage and CPU clock | Windows system APIs. |
| Radeon temperature, usage and fan RPM | AMD ADLX, provided by the installed AMD graphics driver. |
| MSI lighting and Cooler Master display | The Windows USB HID driver. Display layouts also need the telemetry sources they select. |
| Portable desktop runtime | Setup bundles .NET, WinUI and the app's libraries. |

MasterCTRL, MSI Center and OpenRGB are unnecessary for normal use. HWiNFO is only used when explicitly selected with `--hwinfo` in the CLI.

## Portable setup

Run the x64 portable setup or extract the portable ZIP into an empty folder, then open `RGfanboy.exe` inside it. Both packages include the app and its runtimes. Keep the entire folder together when you move it. Profiles stay under `%LOCALAPPDATA%\RGfanboy`.

To build the installer, use PowerShell 7, the x64 .NET 10 SDK and [portable NSIS](https://nsis.sourceforge.io/Download). From the repository root, run the following with the path to your MakeNSIS executable.

```powershell
.\tools\Build-PortableInstaller.ps1 -MakeNsis (Get-Command makensis.exe -ErrorAction Stop).Source
```

The script stages a fresh self-contained build and writes the installer and its SHA-256 file to `dist`.

## Run from source

Use the x64 .NET 10 SDK on Windows 11. Build from the repository root in PowerShell.

```powershell
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet) { $dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe' }
& $dotnet build .\src\RGfanboy.Desktop --configuration Release --self-contained true
if ($LASTEXITCODE -eq 0) {
    Start-Process .\src\RGfanboy.Desktop\bin\Release\net10.0-windows10.0.26100.0\win-x64\RGfanboy.exe
}
```

Live monitoring starts when RGfanboy opens. **Home** shows CPU and GPU temperatures, EZ-Connect RPM, recent temperature history and the current cooling, lighting and display states. The last sample time stays visible when monitoring pauses. Readings become stale after six seconds and unavailable readings are shown separately from 0 RPM. System, Light and Dark themes are available. The title bar shows RGfanboy's own CPU usage and RAM working set.

- **Cooling** shows CPU and GPU temperature and usage, GPU fan RPM and the motherboard's available tachometers and duty readings. Fans sharing a splitter may expose one tachometer. Quiet, Standard and Performance request the higher duty from the CPU and available Radeon RX 7800 XT edge-temperature curves. Each preset controls EZ-Connect only, with the BIOS setting the minimum airflow and an 80 °C CPU emergency threshold for full duty. Drag the custom CPU curve points or enter exact temperatures and whole duty percentages. Edits stay in the draft until **Start custom curve**, including while a different curve is running. Cooling shows live CPU temperature, requested and measured duty, and fan RPM together. **Stop fans** sits beside the control status while the BIOS restoration check verifies the handoff.
- **Lighting** detects MSI Mystic Light through Windows HID. Each header shows its fixed hardware label, optional custom name and last confirmed output. The selected headers are listed above the lighting controls. In **Solid** mode, swatches, the colour picker and complete hex input update the selected header or checked group live. In an effect mode, edits stay in the editor until **Apply effect**. **Board breathing** and **Board colour ring** use the motherboard's effect modes at Slow, Medium or Fast and retain their configuration after RGfanboy exits while the controller is powered. Group apply sends the selected settings together. Custom crossfade runs in RGfanboy and uses the same timeline for grouped headers. **Stop software effects** holds the last colour sent by the app. Use **Turn off** or apply another mode to replace a board effect.
- **AIO display** offers GPU, CPU and Cooling presets. Configure the temperature source, RPM source, units, temperature bar and outer segment ring independently. Rotate the selected layout with a second preset at a configurable interval. The fixed-segment preview uses existing monitor readings when idle and the last sent frame during playback. It shows the CPU usage and clock digits and switches between configured layouts. It supports telemetry layouts and the ARGB ring, with image and wallpaper playback requiring different display hardware.
- **Profiles** saves the custom fan curve, a single solid lighting colour and a CPU or GPU display preset. **Load settings** fills in the controls. **Run routine** also performs the single action saved with the profile.

RGfanboy resumes the last confirmed lighting output, active AIO layout and active cooling curve on launch. Explicitly stopping the display or returning to BIOS disables that output's automatic resume. Timed boosts expire normally. **Use selected at launch** gives the profile's routine priority for the feature it controls. **Clear startup profile** returns that feature to its remembered output. Routines that use PawnIO need the signed driver. Existing profiles that selected HWiNFO now select the native CPU source.

With the Windows service disabled, closing the window during lighting effects, AIO telemetry or fan control keeps RGfanboy running in the notification area. Reopening the executable shows the existing window. **Quit and stop live output** ends the streams and waits for fan control to return to the BIOS. Static lighting stays at the last colour the controller received while powered. The LCD needs a continuous USB stream.

### Startup options

- **Windows service** → **Install and start** copies a self-contained runtime to the administrator-protected `%ProgramFiles%\RGfanboy Service` folder. Windows starts **RGfanboy Hardware Output** (`RGfanboyOutput`) as LocalSystem at boot, including when nobody is signed in. It uses the last applied lighting, active AIO layout and continuous cooling curve. The same device and driver requirements apply. Service errors are recorded in `last-error.txt` in the service folder.
- Opening the desktop hands control to the window. Closing it returns control to the service. Software lighting cycles and timed AIO layouts start from the beginning on handover. The LCD can briefly pause while the two processes exchange control. Active fan overrides go through the existing BIOS restoration check before handover. With the service installed, its machine-wide output settings take priority over per-user startup routines.
- Choose **Remove** to unregister the service and remove its runtime and machine-wide output settings. To update the service binary, remove it and install again from the updated self-contained build.
- **Sign-in startup** → **Enable** is available for per-user startup in the notification area. Choose **Disable** to remove its Task Scheduler entry. While the service is installed, the sign-in task leaves control with the service. If you move the portable folder, enable sign-in startup again from the new location. [Windows logon tasks](https://learn.microsoft.com/en-us/windows/win32/taskschd/starting-an-executable-when-a-user-logs-on)

Profiles are stored in `%LOCALAPPDATA%\RGfanboy\Profiles` and the startup profile preference in `%LOCALAPPDATA%\RGfanboy\startup.json`. The app theme, lighting aliases, saved swatches and remembered outputs are stored in `%LOCALAPPDATA%\RGfanboy\appearance.json`.

If the Windows SDK resource compiler reports `PRI210` when building on a different drive from the temp directory, point `TEMP` and `TMP` at a writable directory on the repository drive for that build shell.

## Run discovery

Use the x64 .NET 10 SDK on Windows 11. Run these commands from the repository root in PowerShell.

```powershell
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet) { $dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe' }

& $dotnet run --configuration Release --project .\src\RGfanboy.Discovery -- usb
& $dotnet run --configuration Release --project .\src\RGfanboy.Discovery -- sensors
& $dotnet run --configuration Release --project .\src\RGfanboy.Discovery -- sensors --watch
```

- `usb` lists present USB IDs, driver services and device descriptions through Windows Plug and Play. The output omits USB instance identifiers.
- `sensors` takes a single snapshot of GPU edge and hotspot temperatures, fan RPM and available GPU usage through the installed AMD graphics driver. A supported reading of `0 RPM` is displayed as zero.
- `sensors --watch` prints time-stamped GPU readings about every two seconds. Press Ctrl+C to stop, or use `sensors --watch --count 10` for ten samples.

Monitoring runs in the foreground for the duration of the command. Discovery uses Windows metadata and installed AMD telemetry. The BIOS retains control of the motherboard fans.

## Optional CLI diagnostics via HWiNFO

The desktop app reads these sensors through PawnIO. For a comparison with the legacy CLI reader, start [HWiNFO64 Portable](https://www.hwinfo.com/download/) in **Sensors-only** mode and enable **Shared Memory Support**. Close it before running a fan override.

```powershell
& $dotnet run --configuration Release --project .\src\RGfanboy.Discovery -- sensors --hwinfo
& $dotnet run --configuration Release --project .\src\RGfanboy.Discovery -- sensors --hwinfo --watch --count 4
```

HWiNFO runs separately and provides the hardware readings. The CLI opens the export read-only and checks its timestamp. If HWiNFO stops publishing, the CLI reports that the readings are unavailable. The free edition limits shared-memory support to 12 hours per activation. [HWiNFO licensing](https://www.hwinfo.com/licenses/)

## Motherboard fan detection and manual control

On the MSI MS-7E62, run these commands from an elevated PowerShell with the official signed [PawnIO driver](https://pawnio.eu/) installed. Close HWiNFO and other fan utilities before applying an override.

```powershell
& $dotnet run --configuration Release --project .\src\RGfanboy.Discovery -- fans list
& $dotnet run --configuration Release --project .\src\RGfanboy.Discovery -- fans set ez-conn 100 --seconds 8
```

`fans list` reports the controller's PWM duty and any available tachometer reading for each channel. `fans set` holds the EZ-Connect case-fan output at the requested duty for 3–30 seconds. It requires a running fan and a request at least 10 percentage points above the measured baseline. The app requests the original controller settings on completion, Ctrl+C or a handled error, then checks duty and RPM for up to a minute while the BIOS ramps the fan down. A forced termination or system failure can interrupt restoration.

## Custom fan curves

Edit a copy of the [example curve](docs/ez-conn.curve.json). Supply 2–16 points with strictly increasing `temperatureC` values and nondecreasing integer `dutyPercent` values from 0–100. The CLI interpolates between points and rounds duty up.

```powershell
& $dotnet run --configuration Release --project .\src\RGfanboy.Discovery -- fans curve check .\docs\ez-conn.curve.json
& $dotnet run --configuration Release --project .\src\RGfanboy.Discovery -- fans curve ez-conn .\docs\ez-conn.curve.json --count 6
```

The check command validates the JSON without elevation. Run curve control from an elevated terminal with the same driver and fan-tool requirements as manual control. It reads the Ryzen package temperature directly and samples about every two seconds. Omit `--count` to run in the foreground until Ctrl+C.

- Normal control starts when curve demand is at least 10 percentage points above measured firmware duty. Active boosts ignore increases smaller than three points.
- Falling demand hands control back to the BIOS after three consecutive samples at least five points below the held duty. A later boost starts from a fresh firmware reading.
- At 80 °C the app requests 100% duty on EZ-Connect. The thermal threshold resets at 75 °C and regular curve hysteresis then applies.
- Missing or implausible CPU data, loss of duty or RPM feedback, or unconfirmed duty readback ends the run. When an override is active, completion, Ctrl+C and handled failures request restoration and check the measured duty and RPM. Forced termination, a driver hang or system failure can interrupt that handoff.

## Motherboard ARGB

The direct backend uses the Windows HID driver for the MSI MAG B850 TOMAHAWK MAX WIFI (MS-7E62). A standard Windows account can set one solid colour per header. LED counts are unnecessary for solid colours. Close any other app that is actively controlling the same device.

From the repository root, run:

```powershell
& $dotnet run --configuration Release --project .\src\RGfanboy.Discovery -- rgb list
& $dotnet run --configuration Release --project .\src\RGfanboy.Discovery -- rgb set JAF 204080
```

- `rgb list` checks the device identity and reads its current configuration. It lists `JAF` and `JARGB 1` through `JARGB 3`.
- `rgb set` accepts six hex digits in red, green and blue order. Quote zone names containing spaces, such as `"JARGB 3"`. Use `000000` to turn the group off.
- RGfanboy edits the live configuration and checks the controller's readback. It leaves the board's saved settings in place. Use an RGfanboy profile to reapply a colour when the app opens.

On the target wiring, JAF controls the three side fans, rear fan and case light strip. JARGB 3 controls the three radiator fans and the ring around the AIO display. [Supported controller and verification](docs/project-brief.md#native-motherboard-lighting)

## Cooler Master AIO display

```powershell
& $dotnet run --configuration Release --project .\src\RGfanboy.Discovery -- display info
& $dotnet run --configuration Release --project .\src\RGfanboy.Discovery -- display watch --count 5
& $dotnet run --configuration Release --project .\src\RGfanboy.Discovery -- display watch --gpu --count 5
```

`display info` reads the USB HID identity and report lengths. The write path targets `MLQ-Core-Nex-Digital-WH` (`2516:0234`, device version `0x1003`). Close MasterCTRL before running `display watch` so RGfanboy can open the display exclusively.

For direct motherboard readings on the target PC, run `display watch` from an elevated terminal with PawnIO installed. Add `--hwinfo` to use the HWiNFO shared-memory export instead. The display gets CPU package temperature, CPU load, the Windows-reported clock and CPU fan RPM about every two seconds. In `--gpu` mode, the Radeon RX 7800 XT provides edge temperature and fan RPM through ADLX. That mode runs as a standard user. Omit `--count` to run until Ctrl+C.

The display commands send telemetry to the segmented screen through USB. On the test unit, the screen went blank after updates stopped. The pump and fan speeds are controlled through their motherboard headers. The physical RGB ring is on the motherboard ARGB group, described above.

## Verify the build

Run the hardware-independent checks with the same SDK.

```powershell
& $dotnet run --configuration Release --project .\tests\RGfanboy.Discovery.Tests
```

See the [project brief](docs/project-brief.md) for the target PC findings and remaining checks.
