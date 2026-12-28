# System Monitor

A tiny always-on-top desktop widget for Windows that shows live CPU, RAM, GPU, VRAM, disk and network usage.

![System Monitor widget](docs/screenshot.png)

- One small C# file, no installer, no dependencies, no admin rights.
- Lightweight: about 30 MB of RAM, updates once per second.
- Reads data locally only (Windows APIs, WMI and performance counters). Nothing is sent anywhere.

## What it shows

| Row | Value |
|---|---|
| CPU | Total CPU usage |
| RAM | Used / total physical memory |
| GPU | GPU engine utilization |
| VRAM | Dedicated video memory used / total |
| C:, D:, ... | Used / total space on each fixed drive |
| NET ↓ / NET ↑ | Download and upload speed |

Hover over the widget to see the CPU model, core/thread count, process count and GPU name.

## Usage

- **Move:** drag with the left mouse button.
- **Right-click menu:** Opacity, Always on top, Start with Windows, Exit.
- Position, opacity and always-on-top are remembered in `HKCU\Software\SystemMonitorWidget`.
- "Start with Windows" adds an entry under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`.

## Build

Requires only the .NET Framework 4.x compiler that ships with Windows:

```bat
build.bat
```

This produces `SystemMonitor.exe` next to the source. Run it by double-clicking.
