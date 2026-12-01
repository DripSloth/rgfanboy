# Repository instructions

- Read [docs/project-brief.md](docs/project-brief.md) before making architecture or hardware changes.
- Record verified hardware findings and decisions in the brief. Mark assumptions and open questions explicitly.
- Keep hardware access separate from the UI and fan-curve logic so the logic can be tested without the target PC.
- During hardware discovery, perform read-only checks. Leave fan control with the BIOS and avoid writes to device interfaces.
- Read [docs/roadmap.md](docs/roadmap.md) when planning work or starting a new milestone.
