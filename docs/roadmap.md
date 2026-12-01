# Development roadmap

| Version | Milestone |
| --- | --- |
| v0.1.0 | Hardware discovery and read-only sensor monitoring (complete) |
| v0.2.0 | Motherboard fan detection and manual control (complete) |
| v0.3.0 | Custom fan curves and thermal safety mechanisms (complete) |
| v0.4.0 | RGB controller integration (complete) |
| v0.5.0 | Direct Cooler Master display communication (complete) |
| v0.6.0 | Unified graphical interface (complete) |
| v0.7.0 | Profiles, automation and system tray (complete) |
| v0.8.0 | Performance optimisation (complete) |
| **v1.0.0** | **Stable portable release (local build complete)** |

## Milestone order

Validate hardware access before investing heavily in the graphical interface. Confirm motherboard controller compatibility and identify the cooler's actual USB interface so the UI can be designed around verified capabilities. Review dependency licences before adopting hardware-access libraries. Implement safe cooling fallbacks as part of the fan-curve and thermal safety milestone.

Keep Windows driver signing, Memory Integrity and other Windows security protections enabled when evaluating and implementing hardware access.

Read-only discovery verified live CPU temperature, motherboard tachometers and GPU metrics. Manual and curve testing verified EZ-Connect speed changes and restoration. RGB testing verified separate lighting groups for the four case fans and case light strip on JAF and the radiator fans and AIO ring on JARGB 3. Direct USB telemetry produced visible readings on the Cooler Master display. The WinUI interface exercised these backends and verified a saved startup routine and native tray controls. Keep the hardware inventory, verified findings and open questions in the [project brief](project-brief.md).
