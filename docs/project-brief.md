# Project brief

## Goal

Build one lightweight Windows 11 desktop app for custom fan curves, RGB control and the features supported by the Cooler Master AIO display. RGfanboy owns the hardware sessions so day-to-day control requires only this app and the relevant drivers. Keep idle resource use low.

## Decisions

- Use C#. Choose WinUI 3 with Windows App SDK 2.7.0 for the desktop interface. Native Windows 11 navigation, theming, accessibility and colour picking support the application's controls and day-to-day use. The unpackaged x64 app carries the WinUI runtime locally and shares the tested C# hardware backends with the CLI. [WinUI overview](https://learn.microsoft.com/windows/apps/winui/winui3/) · [Windows App SDK release channels](https://learn.microsoft.com/windows/apps/windows-app-sdk/release-channels)
- Keep hardware access separate from the UI and fan-curve logic so the logic can be tested without the target PC.
- Use an x64 .NET 10 console tool for snapshots, foreground monitoring, fan control, motherboard lighting and display telemetry. Hardware providers sit behind the console entry point. See the [build and run commands](../README.md).
- Use Windows Configuration Manager for present USB metadata and evaluate the installed AMD ADLX driver library locally for GPU readings. Any external release that includes ADLX integration needs a distribution review under the [AMD ADLX SDK licence](https://github.com/GPUOpen-LibrariesAndSDKs/ADLX/blob/main/ADLX%20SDK%20License%20Agreement.pdf), including its object-code distribution and end-user licence provisions. The prototype uses the system copy of the DLL.
- Watch mode requests one ADLX tracking session, reads the latest buffered GPU metrics about every two seconds and balances the tracking request when it exits. It leaves the driver sampling interval and history settings alone. [AMD GPU metrics history API](https://gpuopen.com/manuals/adlx/adlx-sdk-references/adlx-interfaces/performance-monitoring/iadlxperformancemonitoringservices/getgpumetricshistory/)
- Use HWiNFO64 Shared Memory Support as an optional discovery source for CPU temperature and motherboard RPM. The CLI reads the producer's current snapshot and preserves the original channel labels. HWiNFO runs separately with its own licence and driver. The project contains its reader only. [Shared-memory format reference](https://github.com/templarfelix/hwinfo-mcp/blob/8fa8edcc45a7426e484d57b2aeb1ddf8c6781610/internal/hwinfo/layout.go) · [HWiNFO licensing](https://www.hwinfo.com/licenses/)
- Use LibreHardwareMonitorLib `0.9.7-pre759` for direct MSI motherboard fan access through the official signed PawnIO driver. This revision saves and restores the NCT6687D-R's original manual-mode bit and command value. The stable `0.9.6` source does not reliably restore that bit. The NuGet library is MPL-2.0. The driver is a separate prerequisite. [Pinned controller implementation](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/54f40220155b83bc0e30698b3f22e8dd966e3549/LibreHardwareMonitorLib/Hardware/Motherboard/Lpc/Nct677X.cs#L1449-L1531) · [Library licence](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/54f40220155b83bc0e30698b3f22e8dd966e3549/LICENSE) · [PawnIO editions](https://pawnio.eu/)
- Read the 7800X3D's `Core (Tctl/Tdie)` directly for curve control. The pinned library can retain its previous value when the PCI bus lock is unavailable. The reader clears the sensor history and requires a new history entry within each poll. [Pinned CPU implementation](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/54f40220155b83bc0e30698b3f22e8dd966e3549/LibreHardwareMonitorLib/Hardware/Cpu/Amd17Cpu.cs)

## Target hardware

| Component | Reported configuration |
| --- | --- |
| Motherboard | MSI MAG B850 TOMAHAWK MAX WIFI |
| CPU | AMD Ryzen 7 7800X3D |
| GPU | AMD Radeon RX 7800 XT |
| Case | Lian Li V100R with three side fans and one rear fan |
| AIO | Cooler Master MasterLiquid Core Nex Digital 360 ARGB with three top radiator fans and a USB-connected display |
| Case fan and lighting harness | Connected via the MSI EZ Conn breakout |

## First milestone

**v0.1.0 — Hardware discovery and read-only sensor monitoring (complete).** Discovery used read-only app interfaces with the BIOS in charge of the fans. See the [development roadmap](roadmap.md) for the milestone sequence.

Identify the AIO's USB device, the available temperature and RPM readings, and candidate interfaces for PWM, ARGB and the display. Record evidence from the target PC and any checks still pending. Track device and sensor visibility, readable values and verified control capability as distinct findings.

### Verified findings

Checked on 1 December 2026 on Windows 11 build `26300.10075`. Firmware and Windows identify the MSI MAG B850 TOMAHAWK MAX WIFI (MS-7E62, BIOS `2.A66`), Ryzen 7 7800X3D and Radeon RX 7800 XT.

| Area | Observed on the target PC |
| --- | --- |
| AIO display visibility | `USB\VID_2516&PID_0234` reported `MLQ-Core-Nex-Digital-WH` and used the Windows `HidUsb` service. Windows exposed a HID collection with usage page `0x00FF`, usage `0x0001`. |
| MSI lighting visibility | `USB\VID_0DB0&PID_0076` reported `MYSTIC LIGHT` and used `HidUsb`. Its HID collection reported usage page `0xFF00`, usage `0x0001`. |
| GPU readings | The installed ADLX library (`1.5.0.124`) reported 43 °C edge, 55 °C hotspot and 0 RPM on the RX 7800 XT in one snapshot. The integrated Radeon reported 35 °C edge with hotspot and RPM unavailable. |
| Live GPU monitoring | Watch mode reported changing temperatures on both GPUs and both zero and nonzero RPM on the RX 7800 XT. A 10-sample run took 20.15 seconds, used 125 ms of process CPU time and reached 31 MiB sampled working set. Those figures cover only the CLI process. Ctrl+C ended a separate isolated console run with exit code 0. |
| CPU and motherboard tachometers | The publisher-signed HWiNFO64 Portable `8.60-6120` export (SM2 format `2.1`) reported `CPU (Tctl/Tdie)` at 48.25 °C in one CLI snapshot. Under the MSI MS-7E62 sensor group labelled `Nuvoton NCT6687D`, the same snapshot reported `CPU` at 940 RPM, `PUMP SYS1` at 2,371 RPM and `EZ Conn` at 991 RPM. Additional channel labels returned zero. The non-elevated CLI read the export in the same Windows session. |
| Live CPU and motherboard monitoring | Four consecutive combined samples reported 48–54.88 °C for `CPU (Tctl/Tdie)`, 1,072–1,148 RPM for `CPU`, 2,479–2,625 RPM for `PUMP SYS1` and 1,119–1,242 RPM for `EZ Conn`. When the producer closed during an earlier run, the CLI reported that shared memory was unavailable and exited with status 1. |
| Windows sensor queries | `root/wmi:MSAcpi_ThermalZoneTemperature` returned `Not supported`. `root/cimv2:Win32_Fan` returned zero instances. The Thermal Zone Information performance counter could be listed, but sampling returned `0x800007D1`. The `MSI_BiosSetting` and `AMD_ACPI` WMI classes listed only `Active` and `InstanceName` as instance properties. |
| AMD CPU telemetry components | AMD-signed `CPUMetricsServer.exe` is installed with Adrenalin and Windows reported the `AMDRyzenMasterDriverV32` driver running. No CPU reading was verified through these components. |
| Security during testing | Windows reported that virtualisation-based security was running and Memory Integrity was off. The project made no security configuration changes. Compatibility with Memory Integrity enabled remains to be verified. [Microsoft Device Guard status values](https://learn.microsoft.com/en-us/windows/security/hardware-security/enable-virtualization-based-protection-of-code-integrity) |
| Control capability | Discovery did not issue control commands. Independent PWM and ARGB groups and display commands remain unverified. |

## Motherboard fan control

**v0.2.0 — Motherboard fan detection and manual control (complete).** The direct probe detected a Nuvoton NCT6687D-R on the MSI MS-7E62 through the existing signed PawnIO driver. Elevation was required for controller access. It reported 58% and 1,061 RPM for EZ-Connect, 37% and 971 RPM for CPU Fan, and 74% and 2,424 RPM for Pump Fan in one snapshot. System fan channels reported duty but zero RPM.

The manual command targets the EZ-Connect duty and tachometer pair. It allows a timed increase, then requests original controller settings and polls for the duty to return near baseline. The CPU, pump, chipset and system channels appear in the listing for telemetry.

| Live EZ-Connect test on 1 December 2026 | Duty | Tachometer |
| --- | ---: | ---: |
| Before the override | 60% | 1,088 RPM |
| End of an eight-second manual hold | 100% | 1,801 RPM |
| Restoration check at command exit | 66% | 1,219 RPM |
| Independent read about four seconds later | 58% | 1,077 RPM |

The successful command took 26.3 seconds including restoration checks. An earlier three-second restoration check read 96% before duty fell further, so the CLI now polls for up to a minute. The live test verified the physical speed response and return near the initial output. The mapping from this single tachometer to each physical fan still needs inspection. Memory Integrity was already off on the test PC, so enabled-state compatibility remains open.

## Custom fan curves and thermal safety

**v0.3.0 — Custom fan curves and thermal safety mechanisms (complete).** The optional foreground run evaluates a validated JSON curve about every two seconds using fresh CPU Tctl/Tdie samples. It increases only the verified EZ-Connect output. Lower demand releases the hardware to the BIOS before a new override can start.

AMD specifies an 89 °C Tjmax for the Ryzen 7 7800X3D. The app uses an 80 °C full-duty threshold and 75 °C reset as a local policy for case airflow. Missing temperature, invalid tachometer or failed duty verification ends the run and requests restoration if a hold was active. Restoration remains best effort if the process is forcibly terminated or the driver hangs. [AMD processor specifications](https://www.amd.com/en/products/processors/desktops/ryzen/7000-series/amd-ryzen-7-7800x3d.html)

An elevated telemetry probe on 1 December 2026 measured four fresh CPU readings from 53.25–59 °C through the existing PawnIO driver. The four-update freshness check took 2.6–21.1 ms per sample in that probe.

| Live six-sample curve test on 1 December 2026 | Duty | Tachometer |
| --- | ---: | ---: |
| Independent baseline | 59% | 1,095 RPM |
| First verified curve override at 50.38 °C | 90% | 1,678 RPM |
| Highest verified curve override at 70.5 °C | 99% | 1,818 RPM |
| Independent reading after restoration | 61% | 1,134 RPM |

The trial verified changing real PWM and RPM in response to the curve and a return near the original output. A separate active-override Ctrl+C test returned exit code 0 after 12.1 seconds. An independent read showed 64% duty both before and after cancellation, with 1,143 RPM before and 1,196 RPM after. The emergency threshold, lost telemetry, stalled tachometer and failed readback were tested with simulated readings.

## Motherboard lighting

**v0.4.0 — RGB controller integration (complete).** The initial commissioning used OpenRGB 1.1 and its SDK v6 protocol to map the target headers. Its Direct mode required configured LED counts. The v0.8.2 native backend supersedes that runtime path. [MS-7E62 controller support](https://gitlab.com/CalcProgrammer1/OpenRGB/-/merge_requests/3210)

| Check on 1 December 2026 | Result |
| --- | --- |
| Live MSI controller and backend | Portable OpenRGB 1.1 identified `MSI MYSTIC LIGHT` through USB HID `0DB0:0076` on the MS-7E62 using a standard Windows account. The isolated server listened only on `127.0.0.1:6742`. OpenRGB sent its normal controller setup during detection. |
| Live CLI zone inventory | Direct mode exposed `JAF` and `JARGB 1` through `JARGB 3`. All four reported zero configured LEDs and a maximum of 240 per zone. The maximum is a controller capability. |
| Live write guard | `rgb set JAF 102030` exited with an explicit zero-LED error before sending a colour update. |
| Colour command integration | A simulated SDK server confirmed the CLI sent the requested RGB bytes for only the named zone. A server rejection and a mismatched colour readback both returned an error. |
| Live JAF colour commands | An isolated OpenRGB session temporarily configured one LED on JAF. Four RGfanboy commands alternated `#600000` and `#000060` every four seconds, and OpenRGB returned the requested colour value each time. The test returned all four zones to their initial zero configured LEDs and closed the test server. |
| Physical JAF response | The operator observed the three Lian Li side fans, rear fan and case light strip change colour together. The group started dark and stayed blue when the test reset the configured LED count to zero. The operator confirmed the group went dark again after applying `#000000` before restoring the count. |
| JARGB sweep | OpenRGB returned the expected colour for a one-LED command on each of `JARGB 1` (green), `JARGB 2` (amber) and `JARGB 3` (purple). Each zone count returned to zero after testing. The operator observed the Cooler Master radiator fans and the ring around the AIO display turn purple and retain that colour. No physical mapping was established for JARGB 1 or JARGB 2. |
| JARGB 3 restoration | The radiator fans and AIO ring started dark. OpenRGB confirmed `#000000` on JARGB 3, then all zone counts returned to zero and the test server closed. The operator confirmed that the radiator fans and ring went dark again. |
| GPU lighting | The operator observed that the Radeon RX 7800 XT stayed solid blue throughout the motherboard ARGB tests. GPU lighting control remains untested. |

The 761-byte OpenRGB driver can resend cached data for all headers when updating one zone. The SDK confirmation reflects the server's colour buffer. The operator observed JAF dark while JARGB 3 stayed purple, confirming separate colour control for the two groups. The full LED counts and recovery of arbitrary firmware effects remain open. [Pinned OpenRGB driver](https://github.com/CalcProgrammer1/OpenRGB/blob/8e16de2/Controllers/MSIMotherboardController/MSIMotherboard761Controller/MSIMotherboard761Controller.cpp)

## Cooler Master digital display

**v0.5.0 — Direct Cooler Master display communication (complete).** The Windows HID backend targets `MLQ-Core-Nex-Digital-WH` (`2516:0234`, device version `0x1003`, usage `0x00FF:0x0001`). `display info` reads the device metadata. A foreground session opens the HID collection exclusively and sends 64-byte output report `0x10` about every two seconds. Report layout is based on the same-model Linux observation, and the Windows implementation uses the inbox HID driver. [Same-model protocol reference](https://github.com/TheSweetAcid/cooler-master-aio-linux#known-payload-map) · [Microsoft HID output reports](https://learn.microsoft.com/en-us/windows-hardware/drivers/hid/sending-hid-reports)

The CPU page takes package temperature and CPU fan tachometer readings from the existing motherboard provider or optional HWiNFO shared memory. The GPU page uses Radeon RX 7800 XT edge temperature and fan RPM from ADLX. Both pages use Windows CPU busy time, average reported clock and a CPU load bar. The sensor clock is Windows' reported rate from `ProcessorInformation`. The physical RGB ring has its own motherboard lighting path on JARGB 3. [Microsoft CPU timing API](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-getsystemtimes) · [Microsoft CPU clock definition](https://learn.microsoft.com/en-us/windows/win32/power/processor-power-information-str)

| Check on 1 December 2026 | Result |
| --- | --- |
| Live HID detection | Windows reported 64 bytes each for input, output and feature reports on the target collection. |
| Live GPU telemetry writes | The standard-user CLI completed five output writes and exited successfully. GPU edge temperature was 45–46 °C, Windows reported 4,201 MHz, and the GPU fan was stopped at 0 RPM. |
| Live CPU and GPU sequence | An attended run completed five writes per mode. The CPU page sent package temperatures from 57 down to 47 °C and CPU fan readings from 1,035 to 1,137 RPM. The GPU page then sent 42–43 °C edge temperature and 0 RPM. Both commands exited with status 0. |
| Physical display and idle behaviour | The operator observed figures consistent with the attended test and confirmed the screen went completely dark after the sender stopped. The exact blanking delay and individual icons and bars were not measured. |
| Missing optional sensor source | `display watch --hwinfo --count 1` reported missing HWiNFO shared memory and exited with status 1 before sending a report. |

## Desktop interface

**v0.6.0 — Unified graphical interface (complete).** The x64 WinUI app exposes the same backends as the CLI. The initial preview started with a standard-user snapshot and held one hardware operation at a time. The Cooling view can open a separate elevated window for the PawnIO backend. Closing during a fan override requests cancellation and waits for the shared BIOS restoration check before closing.

On the test PC, terminating and then reinitialising ADLX in one process caused an access violation in the second native initialisation call. The desktop keeps one initialised ADLX session for the window's lifetime and requests metric tracking only while a live monitor or GPU display session is active. [AMD ADLX interface lifetime guidance](https://gpuopen.com/manuals/adlx/programming-with-adlx/adlx-programming-guide/quick-start/initializing-adlx-with-the-adlx-helpers/)

| Preview check on 2 December 2026 | Result |
| --- | --- |
| WinUI window and monitor | The unpackaged Release executable opened as a standard user. UI automation started live sampling, observed three samples, and stopped the session. The window rendered the Radeon temperature and history. |
| Curve editor | The sample curve displayed four points. UI automation added and removed a point, and the validated JSON model passed a save and reload round-trip. The standard-user fan boost was disabled. |
| Lighting | When OpenRGB was absent, the UI reported the missing controller and disabled Apply. A simulated controller with two configured JAF LEDs received the expected single-zone `#102030` update from the GUI. |
| AIO display | The GUI identified the 64-byte USB output report and sent live Radeon telemetry, including a 46 °C sample, through the existing HID writer. UI automation stopped the sender and confirmed the idle status. |
| Elevated timed fan boost | The GUI reported 66% and 1,202 RPM before the boost, 100% and 1,829 RPM during it, then 70% and 1,267 RPM after the shared restoration check. |
| Elevated Stop | A separate boost was stopped during its hold. The GUI returned to `Stopped` after the cancellation path finished. A follow-up automation read did not run because the read button was outside the visible scroll area. |

The dark desktop and a compact layout were checked at 125% scaling. Light, high-contrast and other DPI configurations remain open.

## Profiles, automation and system tray

**v0.7.0 — Profiles, automation and system tray (complete).** Store versioned JSON per Windows user. A profile includes curve points, one lighting header and colour, an AIO source, and a routine. Loading a profile populates the controls. Running it can start monitoring, apply the saved colour, run the case fan curve or send AIO telemetry. The startup selection runs the saved routine when RGfanboy opens.

The standard-user window uses the Windows notification area for Show, Stop and Exit. Hiding keeps the user's active session running. Tray Exit and normal window close share the same cancellation path. Administrator windows keep the hardware controls visible. [Windows notification-area API](https://learn.microsoft.com/en-us/windows/win32/shell/notification-area)

| Check on 2 December 2026 | Result |
| --- | --- |
| Saved profile and launch routine | UI automation saved the current settings and selected live monitoring at launch. A fresh process restored the profile and collected live samples. Clearing startup returned the setting to its default. |
| Hidden monitoring | The window hid with an active monitoring session. Four further seconds in the tray advanced the sample count from two to four. The notification callback reopened the window. |
| Native tray menu | The native menu stopped monitoring, reported `Stopped`, and exited from the tray with status 0. |
| Profile storage | The model checks covered saved settings, duplicate names, invalid curve and colour values, same-directory replacement, concurrent saves, invalid files and removal of the startup link. The temporary GUI test profile was removed after verification. |

## Performance optimisation

The Monitor view loads at startup. Cooling, Lighting, AIO display and Profiles build their controls the first time they open. Startup profiles can load settings before those views exist. Live monitoring still samples every two seconds and keeps up to 60 readings. The window pauses monitor updates in the tray, while minimised, or when another view is selected. On return, the dashboard renders the latest history. Continuous sessions use the footer status and Stop button. The progress animation runs during finite operations and while a session is stopping. [WinUI deferred XAML loading](https://learn.microsoft.com/en-us/windows/apps/develop/platform/xaml/x-load-attribute)

The comparison below used standard-user x64 Release builds on the target PC on 2 December 2026. Each run used three launches with a warm filesystem cache and one 18-second sample per state. The counters cover the desktop app process. One fully busy logical processor uses 1,000 ms of CPU time per second. A reading of 0.00 means the counter did not advance during the sample.

| Measurement | v0.7.0 | v0.8.0, first run | v0.8.0, repeat |
| --- | ---: | ---: | ---: |
| Median time to main window | 339 ms | 324 ms | 292 ms |
| Median time to first sensor snapshot | 583 ms | 578 ms | 569 ms |
| Visible idle CPU | 0.00 ms/s | 42.43 ms/s | 0.00 ms/s |
| Tray idle CPU | 0.00 ms/s | 0.00 ms/s | 0.00 ms/s |
| Visible monitoring CPU | 145.56 ms/s | 2.60 ms/s | 4.33 ms/s |
| Tray monitoring CPU | 7.80 ms/s | 0.87 ms/s | 0.87 ms/s |
| Visible idle working set (mean) | 175.11 MiB | 170.48 MiB | 169.84 MiB |
| Visible idle private commit (end of sample) | 130.34 MiB | 130.12 MiB | 127.75 MiB |

Visible live monitoring used 97–98% less CPU time. Tray monitoring used 89% less. The elevated CPU use in the first visible-idle sample did not recur on the repeat.

Desktop automation verified startup monitoring, a saved curve and lighting and display settings loaded into deferred views, read-only USB display inspection, and the native tray Stop and Exit commands. While minimised, the dashboard stopped updating and caught up on restore. Monitoring also continued in the tray.

## Desktop usability follow-up

**v0.8.1** starts read-only monitoring on launch. The Home toolbar groups fan controls, lighting connection, AIO display and profiles. Pause and single-sample commands sit in the More menu. Hardware actions use text status and a context-dependent Stop button. The title bar samples the app's process CPU time and RAM working set every two seconds while the readout is visible.

Live monitoring can run alongside one control operation. GPU monitoring and AIO GPU mode share the same ADLX session. During a direct motherboard command, the monitor releases its controller instance and uses HWiNFO if available. It continues collecting GPU data and automatically resumes direct motherboard reads when the command finishes. The existing fan stop and shutdown paths wait for BIOS restoration.

In v0.8.1, Lighting reported OpenRGB connection problems in its own view.

On 2 December 2026, the v0.8.1 test used an isolated OpenRGB 1.1 loopback server to enumerate the controller. Desktop automation verified a simulated JAF write while monitoring collected samples. A live Cooler Master GPU session also ran alongside monitoring, including pause and resume, and tray testing confirmed sampling continued while hidden. Elevated PawnIO operation during live monitoring remains open for target-PC verification.

## Native motherboard lighting

**v0.8.2** uses Windows HID directly on the MSI MAG B850 TOMAHAWK MAX WIFI (MS-7E62). It verifies board identity, the `0DB0:0076` device, HID revision `0001`, usage `FF00:0001` and the 761-byte Windows feature buffer. The backend reads report `0x50`, edits one 16-byte lighting record, clears the store flag and verifies the returned mode and colour. This supports whole-header solid colours and Off without an SDK server or LED counts. The implementation uses the published protocol field layout and Windows HID APIs. [MSI 800-series protocol notes](https://github.com/Delcado19/msi-mystic-light/blob/08f00d3d2f21d148daef76921c524bc12c8eb0ed/docs/MB_800_HID_PROTOCOL.md) · [Windows HID feature reports](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/hidsdi/nf-hidsdi-hidd_setfeature)

On 2 December 2026, the standard-user CLI and desktop sent native lighting updates on the target PC with OpenRGB absent. The desktop set JAF to `#180820`, set JARGB 3 to `#081820`, then turned JARGB 3 off while the USB display streamed live GPU telemetry. The controller returned the requested values. The unrelated records stayed byte-for-byte identical and the original report read back after the temporary test.

v0.8.2 gave lighting, the AIO display and cooling independent sessions. In that version, cooling and direct CPU AIO mode opened separate motherboard objects and took turns using PawnIO. Per-LED effects, GPU lighting and the physical wiring on JARGB 1 and JARGB 2 remain unverified.

## Shared motherboard access

**v0.8.3** uses one LibreHardwareMonitor motherboard connection per desktop process. Monitoring, CPU display output and fan control share it. The connection serialises individual driver reads and writes, and the fan routine continues to require fresh CPU readings and verified BIOS restoration. The window closes the shared connection after all active operations finish. Stop fans and Stop display cancel their respective work independently.

The desktop uses direct CPU temperature and fan RPM through the official signed PawnIO driver. Home exposes driver setup and an administrator restart. The display menu offers native CPU and GPU sources, and legacy HWiNFO display profiles load as native CPU. The HWiNFO reader remains in the optional CLI diagnostics. [PawnIO official edition](https://pawnio.eu/) · [HWiNFO licences](https://www.hwinfo.com/licenses/)

On 2 December 2026, the target PC ran live monitoring, CPU AIO display output and a fan curve in one elevated window without HWiNFO. EZ-Connect reported 75% duty at 1,351 RPM before the curve and 96% at 1,799 RPM during it. The AIO received CPU temperature and CPU fan RPM while the override was active. Stop fans completed the BIOS restoration check and left the display streaming. Pausing live monitoring left the display streaming as well. The independent final EZ-Connect read reported 78% and 1,428 RPM. Restart as administrator replaced the standard window with the full-access window.

## Stable portable release

**v1.0.0** uses the product name RGfanboy. Windows opens `RGfanboy.exe` with administrator privileges using its embedded `requireAdministrator` manifest. The NSIS portable setup runs as the invoking user and extracts to an empty folder. The setup bundles the x64 .NET and Windows App SDK runtimes, including the app's compiled XAML and PRI files. The signed PawnIO driver remains a separate one-time prerequisite for motherboard access. Profiles continue to use the existing Windows user directory. [Windows UAC manifests](https://learn.microsoft.com/en-us/windows/win32/secbp/running-with-administrator-privileges) · [Self-contained Windows App SDK deployment](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps)

The local Windows 11 release check compared all 485 extracted files against the staged build, confirmed both embedded execution levels, and verified an ordinary shell launch with Windows elevation. The app loaded .NET and WinUI from the extracted folder, read the PawnIO tachometer, detected MSI lighting and sent live CPU telemetry to the cooler. The elevated window hid to the notification area and restored through a callback from the standard Windows session. All 155 automated checks passed.

The installer and application are unsigned local builds. The package contains dependency notices and uses the AMD graphics driver installed on the target PC. Public distribution still requires a review of end-user terms for the AMD integration and the Windows App SDK. [AMD ADLX SDK licence](https://github.com/GPUOpen-LibrariesAndSDKs/ADLX/blob/main/ADLX%20SDK%20License%20Agreement.pdf)

## Cooling, lighting and display refinements

Read-only checks on 2 December 2026 confirmed that the installed AMD ADLX `1.5.0.124` provider reports RX 7800 XT utilisation alongside temperature and fan RPM. Three samples returned 3–9% usage, 44–45 °C edge temperature and 0 RPM. MSI Mystic Light reported HID revision `0001` and a 761-byte feature buffer. The Core Nex Digital display reported revision `1003` and 64-byte reports. The PawnIO service was registered. The new tachometer inventory still needs an elevated target-PC check.

- Cooling lists the available motherboard PWM and tachometer channels plus the GPU fan reading. Each reading represents a controller channel. The firmware cannot report separate speeds for fans that share one tachometer wire. Quiet, Standard and Performance use the higher of the CPU and available RX 7800 XT edge-temperature duty demands, limited to the verified EZ-Connect channel. Preset duty points are starting values. Thermal and acoustic tuning on the target PC remains open.
- Lighting changes whole headers through the verified volatile report. Breathing, crossfade, alternate and rainbow are generated by RGfanboy at up to eight updates per second. Grouped effects use one elapsed time and one report for the selected headers. Per-LED wiring, sustained physical playback and visual synchronisation remain open.
- The Core Nex Digital exposes fixed segments. The app can select data sources for temperature, RPM and the outer ring, choose the unit and bar output, and rotate layouts. Images and wallpapers require a pixel-addressable panel. The CPU usage and clock digits keep their documented meaning. Physical verification of the new layouts and elapsed rotation remains open. [Cooler Master product documentation](https://legacy.coolermaster.com/en-global/products/masterliquid-core-nex-digital-series/) · [Same-model HID field map](https://github.com/TheSweetAcid/cooler-master-aio-linux#known-payload-map)

## Live lighting edits and output recovery

The desktop serialises MSI HID writes through a single writer. Solid colours take effect as soon as a complete colour is selected. Effect edits are applied explicitly. Replacing the output for one header preserves the timing of effects on other headers. The MSI report format and volatile write flag are retained. RGfanboy stores the confirmed setting for each header and restores it on launch.

Closing the window keeps active software outputs running in the notification area. A full quit stops the Cooler Master stream and returns fan control to the BIOS. This display blanked when its host stream stopped in the earlier hardware check. Remembered display layouts, lighting and continuous fan curves can be restored after Windows sign-in through an opt-in, per-user Task Scheduler entry. Explicit Stop commands update the remembered state. Timed boosts expire without resuming at sign-in. [Windows logon tasks](https://learn.microsoft.com/en-us/windows/win32/taskschd/starting-an-executable-when-a-user-logs-on)

### Optional Windows service

The automatic LocalSystem service uses a self-contained copy in administrator-protected Program Files. It runs a headless entry point in Session 0 and restores the machine-wide copy of the last applied hardware settings. An exclusive request file and hardware lock hold off the service while an elevated desktop window controls the devices. The lock is released only after the process drains the existing output workers. Lighting and display reuse the existing HID protocol and validation. Cooling preserves the existing BIOS restoration and temperature/tachometer checks. The Service Control Manager preshutdown timeout allows up to 75 seconds to finish restoration.

Verified with simulated devices in separate headless and desktop processes. Grouped crossfades and AIO frames started in the headless worker, paused during desktop ownership and resumed after a full desktop quit with the newly applied colour. The existing sign-in launch left the service in control. The release payload reached the Service Control Manager entry point from a standalone runtime copy.

Version 1.0.1 reads fresh filesystem attributes after creating the service folder with its protected ACL. A Windows regression check reproduced the stale attributes from the earlier path and verified that the fresh check accepts the new directory and rejects junctions and ordinary files.

Open hardware check: AMD ADLX, PawnIO and the two HID endpoints need a boot test from Session 0 on the target machine. CPU-only cooling uses PawnIO; a cooling preset can still run from CPU readings when AMD GPU telemetry is unavailable. [Windows service session isolation](https://learn.microsoft.com/en-us/windows/win32/services/interactive-services)

WinUI tests with simulated USB outputs verified live solid edits alongside an effect on another header and continuous display frames, close-to-tray, single-instance reopening, and output recovery from the sign-in launch mode. Windows Task Scheduler accepted the per-user elevated task definition in memory. Task registration, physical playback and recovery through a Windows reboot remain unverified.

## Board-run lighting effects

The OpenRGB MS-7E62 entry uses the 761-byte controller. The reviewed driver exposes Direct mode. OpenRGB's Effects plugin synchronises custom effects by generating and sending frames from software. MSI lists Breathing and Colour Ring for this board, and controller-family protocol research maps them to modes 4 and 5 in the existing `0x50` report. RGfanboy exposes these as board-run modes with three speeds. Group apply sends the selected records together in one report. Custom two-colour crossfade uses a shared software timeline. An equivalent board-run crossfade and phase alignment between physical headers remain unverified. [MS-7E62 support change](https://gitlab.com/CalcProgrammer1/OpenRGB/-/merge_requests/3210) · [OpenRGB Effects plugin](https://openrgb.org/plugin_effects.html) · [MSI effects](https://www.msi.com/Motherboard/MAG-B850-TOMAHAWK-MAX-WIFI/Overview) · [Controller-family HID layout](https://github.com/zergont/msi-x870e-edge-ti-openrgb-linux/blob/main/docs/protocol.md)

On 2 December 2026, each board mode was applied to JAF and JARGB 3 together on the target MS-7E62. The app's writer verified the mode, colour source and speed. A second read more than one second after each writer exited confirmed both mode records. Untargeted records matched the baseline and all 18 original records read back after restoration. The store flag was zero for the tests and restoration. The readback verifies retained configuration. Physical animation, its phase and retention through a power cycle were outside this check.

Version 1.0.2 polls a mismatched feature report again after short delays. Desktop and service playback skip an unconfirmed frame and continue on the same effect timeline. Six consecutive unconfirmed frames still report a controller error. Only confirmed settings are saved. A WinUI test with simulated delayed replies and dropped writes kept a grouped JAF and JARGB 3 crossfade in phase. The cause of the intermittent target-controller readback mismatch and physical verification of this change remain open.

## Desktop controls and telemetry preview

The cooling editor uses the existing curve validation for both pointer and keyboard edits. Each running curve uses a snapshot of the draft. The existing EZ-Connect sessions report when firmware restoration starts and when the measured duty and RPM confirm the handoff. The dashboard uses the existing samples and marks readings stale after six seconds.

The AIO preview uses the same source mapping and segment counts as the HID report. The [Core Nex Digital manual](https://gzhls.at/blob/ldb/5/a/e/c/45cb3594c78d0b61b6582cebd36e1d3478b2.pdf#page=6) and [product image](https://www.ldlc.com/en/product/PB00731452.html) show the fixed digit arrangement and hexagonal outer ring. Exact illumination order and colours of individual physical segments remain open.

## Candidate interfaces

| Area | Candidate and evidence |
| --- | --- |
| Motherboard PWM | MSI documents BIOS Hardware Monitor and the `CPU_FAN1`, `PUMP_SYS1` and `SYS_FAN1–6` headers. Its EZ Conn V2 `JAF_2` pinout exposes tachometer and speed-control lines. The direct Windows backend verified manual control of EZ-Connect. The mapping to physical fan groups and control of the other channels remain open. [MSI manual](https://download-2.msi.com/archive/mnu_exe/mb/MAGB850TOMAHAWKMAXWIFI_English.pdf#page=46) |
| Motherboard ARGB | MSI documents an ARGB data line on `JAF_2` and separate `JARGB_V2` headers. OpenRGB lists JAF and three JARGB zones through Mystic Light HID. The four case fans and case light strip respond together on JAF. The radiator fans and AIO ring respond together on JARGB 3. [MSI manual](https://download-2.msi.com/archive/mnu_exe/mb/MAGB850TOMAHAWKMAXWIFI_English.pdf#page=48) |
| AIO display | Cooler Master documents MasterCTRL support for selecting displayed system data. The project's Windows HID backend drove visible numerical readings on the test unit. The screen blanked after updates stopped. [Cooler Master product page](https://www.coolermaster.com/en-au/products/masterliquid-core-nex-digital-series.html) |
| CPU telemetry | AMD documents CPU temperature in Adrenalin's performance metrics, which could serve as a reference reading. Its Ryzen Master Monitoring SDK is a candidate for read-only integration. Check SDK compatibility, driver requirements and licence terms before adopting it. [Adrenalin performance metrics](https://www.amd.com/en/resources/support-articles/faqs/DH3-038.html) · [AMD monitoring SDK](https://www.amd.com/en/developer/ryzen-master-monitoring-sdk.html) |

## Assumptions

- The case layout, fan counts and EZ Conn breakout routing come from the supplied configuration. The physical fan or group behind each reported tachometer label still needs a wiring check. A zero reading alone does not establish whether a header is unused or a fan is stopped.

## Open questions

- Does the verified direct CPU and motherboard path remain compatible with Memory Integrity enabled?
- Which physical fans, pump and groups correspond to the reported tachometer labels?
- Which individual AIO icons and bars respond to each payload field, and how long does the screen stay on after the sender exits?
- What LED counts cover the full JAF and JARGB 3 groups? Verify any remaining PWM and ARGB groups.
- What is the sustained resource cost of combined CPU, motherboard and GPU monitoring, including the HWiNFO process?
