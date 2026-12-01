# RGfanboy

RGfanboy is a Windows 11 desktop app for monitoring, EZ-Connect fan control, motherboard lighting and Cooler Master display telemetry. It talks directly to the hardware on the tested PC. Windows requests administrator access when you launch it from a standard session. **Get signed PawnIO** opens the official driver download for one-time motherboard setup. The command-line tools remain available from the source checkout. See the [development roadmap](docs/roadmap.md).

## Portable setup

Run `RGfanboy-1.0.0-win-x64-Portable-Setup.exe`, choose an empty folder and open `RGfanboy.exe` inside it. Setup extracts the app and both runtimes into that folder. Keep the entire folder together when you move it. Profiles stay under `%LOCALAPPDATA%\RGfanboy`.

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
& $dotnet build .\src\RGfanboy.Desktop --configuration Release
if ($LASTEXITCODE -eq 0) {
    Start-Process .\src\RGfanboy.Desktop\bin\Release\net10.0-windows10.0.26100.0\win-x64\RGfanboy.exe
}
```

Live monitoring starts when RGfanboy opens. **Home** shows sensor readings and recent temperatures, with shortcuts for fan controls, lighting, the AIO display and profiles. To pause monitoring or read a single sample, open the Home toolbar's **More** menu. The title bar shows RGfanboy's own CPU usage and RAM working set.

- **Cooling** opens, edits and saves the same JSON curves as the CLI. With motherboard access enabled, read fan duty and RPM, run a timed boost or start a curve. **Stop fans** and window close wait for the backend to finish restoring BIOS control.
- **Lighting** detects the MSI controller through Windows HID. Choose a header and apply a solid colour or turn that group off. For profiles, RGfanboy detects the controller automatically when it applies the saved colour.
- **AIO display** sends telemetry over USB. Choose GPU temperature and fan RPM through the AMD graphics driver, or CPU package temperature and CPU fan RPM through PawnIO. Both modes can run alongside fan control, lighting and live monitoring. **Stop display** stops only the display.
- **Profiles** saves the current fan curve, selected lighting header and colour, and AIO source. **Load settings** fills in the controls. **Run routine** also performs the single action saved with the profile.

Choose **Use selected at launch** to load a profile and run its routine whenever RGfanboy opens. **Clear startup profile** returns to live monitoring alone at launch. A routine that uses PawnIO needs the signed driver. Existing profiles that selected HWiNFO now select the native CPU source.

**Hide to tray** keeps an active session running in the background. The monitor keeps sampling and redraws its recent history when you return to it. Use the notification-area icon to show the window, stop active hardware operations or exit. Closing the window requests shutdown and waits for any active fan restoration.

Profiles are stored in `%LOCALAPPDATA%\RGfanboy\Profiles` and the startup preference in `%LOCALAPPDATA%\RGfanboy\startup.json`.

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
- `sensors` takes a single snapshot of GPU edge and hotspot temperatures and fan RPM through the installed AMD graphics driver. It reports unsupported or unreadable metrics as `unavailable`. A supported reading of `0 RPM` is displayed as zero.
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
