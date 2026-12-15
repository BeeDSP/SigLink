# SigLink

A USBi replacement for **ADI SigmaStudio** + **ADAU1701**:
a SigmaStudio channel plugin (C#) ↔ USB-CDC ↔ **ESP32-C3** ↔ I2C ↔ ADAU1701.

Status: **protocol design v0.1 + plugin template** (the plugin does not talk to the device yet; there is no C3 firmware yet).

| Path | Contents |
|---|---|
| `docs/` | Protocol specs (standalone). Start with [docs/README.md](docs/README.md) |
| `plugin/SigLink/` | Channel plugin template (.NET Framework 4.7.2, x86) |
| `fw/` | (not yet) ESP32-C3 firmware |

## Build the plugin

1. Copy `plugin/Directory.Build.local.props.example` → `plugin/Directory.Build.local.props` and set `SigmaStudioDir` to the SigmaStudio install folder (it must contain `BaseLib.dll`, `FixIntLib.dll`, `DataLib.dll`, `Northwoods.Go.dll`).
2. Open `SigLink.sln` in Visual Studio 2019/2022 → build `Debug|x86` (or `dotnet build plugin/SigLink -c Debug`).
3. Output: `plugin/SigLink/bin/x86/Debug/SigLink.dll`.

SigmaStudio DLLs are **never** committed (ADI copyright). `.gitignore` blocks `*.dll`/`*.exe`.

## Installing into SigmaStudio

TODO (open question Q1 in docs/README.md).

## Template state

- Channel: complete per docs/01 §4 (no Windows version check, runs on any Windows that has .NET 4.7.2).
- Driver: **probe mode**. No bridge yet, so it only logs each Package SigmaStudio sends to `%LOCALAPPDATA%\SigLink\log.txt` and reports writes as successful. Use it to answer Q2/Q5/Q6 before the C3 exists. The Package → L2 mapping is a TODO (docs/01 §6).
- Transport: `NullLinkTransport` (never connected). TODO: `SerialLinkTransport` (docs/02).
