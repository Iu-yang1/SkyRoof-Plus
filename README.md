# SkyRoof Plus

**Language:** English | [简体中文](README.zh-CN.md)

<p align="center">
  <img src="docs/images/skyroof_icon.png" alt="SkyRoof Plus" width="112">
</p>

**Integrated Amateur Radio & Satellite Ground Station**

SkyRoof Plus is an open-source Windows platform for amateur satellite communication, weak-signal operation, EME and remote stations. Built on [VE3NEA/SkyRoof](https://github.com/VE3NEA/SkyRoof), it extends the satellite-aware SDR desktop into an integrated environment for orbit prediction, signal processing, radio control and station operation while preserving standalone use.

[**Download**](https://github.com/Iu-yang1/SkyRoof-Plus/releases/latest) · [English guide](docs/fork-guide/overview.md) · [中文指南](docs/zh-cn/fork-guide/overview.md) · [Release notes](RELEASE_NOTES.md) · [Online manual](https://iu-yang1.github.io/SkyRoof/)

**Stable baseline: [v2.0.6](https://github.com/Iu-yang1/SkyRoof-Plus/releases/tag/v.2.0.6) — 2026-12-11.** Windows x64 · .NET 10 · GPL-3.0

## Operating modes

| Mode | Use |
|---|---|
| Standalone | Local hardware, no Station service required. |
| Local Station / IPC | One station computer owns hardware; Desktop controls it locally. |
| Server workspace / Remote client | Station at the radio site, Desktop connects locally or remotely. |
| Web workspace | Browser connects to Station Host; shared supported station operations. |

The same desktop installer supports the different desktop modes. Station clients share one hardware owner instead of independently opening the radio.

## Fork extensions

| Domain | Added or enhanced |
|---|---|
| Orbit & frequency | Orekit / SGP.NET, TLE/OMM, configurable orbit sources and supported JPL ephemerides; independent uplink/downlink base corrections and editable transmitters; two-station EME light-time and Doppler. |
| Frequency tracking | RX AFC V4 (Adaptive/Fast/Sensitive) for FM, CW and identifiable SSB references; CAT and supported software IF correction; independently identified TX own-echo calibration. |
| Radio integration | Embedded SkyCAT, Hamlib, RS-BA1 coexistence, authenticated IC-9700 LAN and IC-705 WLAN, model-specific parameters, CI-V readback and PTT recovery. |
| Signal processing | SDR IQ, 48-kS/s real 12-kHz IF, native AF, SSB/CW/FM demodulation, recording, discontinuity handling and external audio routing. |
| Spectrum | Icom scope alongside the SDR waterfall; GPU/CPU rendering, desktop 2D/3D, incremental waterfall updates and Doppler-aware history. |
| Digital & CW | FT4 and standalone Q65 with AP/AVG, UTC scheduling and EME assistance; Station digital workflows; multi-signal CW tracking, DeepCW, macros and keying. |
| SSTV & telemetry | SSTV RX/TX workspace, templates and logging; satellite-specific decoding, raw IQ/IF recording, offline replay, CRC/CFO/SNR and ARICA-2 image/message workflows. |
| Station operations | Device/Station/DSP/Media/Host/Supervisor processes, shared Desktop/Web operation, rotator feedback and waypoint PARK, RC-3040S LAN, ONVIF and external logbooks. |
| Experience & delivery | English/Chinese UI, themes, DPI/layout improvements, configuration persistence, CI integration and installation/upgrade/rollback testing. |

These are fork-specific enhancements. Original satellite tracking, SDR reception, generic telemetry, SSTV/SSDV, FT4, logging and antenna control are inherited from SkyRoof.

## Get started

Choose the desktop or Station package, set callsign, station location and actual hardware. Verify reception and frequency readback before testing PTT and TX audio with a dummy load.

[Station setup](docs/fork-guide/station-quickstart.md) · [IC-705 WLAN](docs/fork-guide/ic705-wlan.md) · [Q65 / EME and telemetry](docs/fork-guide/weak-signal-and-telemetry.md) · [AFC](docs/fork-guide/afc.md) · [CW](docs/users_guide/cw_console.md) · [SSTV](docs/fork-guide/sstv-console.md)

## Release and validation

Exact source baseline: [`7367a90`](https://github.com/Iu-yang1/SkyRoof-Plus/commit/7367a907cb249c9a60743b6cd3655427aa979e13). [Integrated release](https://github.com/Iu-yang1/SkyRoof-Plus/actions/runs/48711102077) · [Compile/test](https://github.com/Iu-yang1/SkyRoof-Plus/actions/runs/48711102036) · [aislop](https://github.com/Iu-yang1/SkyRoof-Plus/actions/runs/48711102105) — all passed.

The release contains desktop and Station installers, ZIP packages and SHA256SUMS.txt. Installers are unsigned. Automated acceptance does not establish physical RF sensitivity, EME QSO performance, mechanical accuracy or WAN performance. IC-705 is single-receiver/half-duplex; other model adapters do not imply feature parity. Native WLAN/RF and experimental satellite services still require field validation.

## Build and contribute

Windows + Visual Studio 2026 + .NET 10; clone recursively or run `git submodule update --init --recursive` before building SkyRoof.sln.

[Stable baseline](docs/architecture/release-baseline-v2.0.6.md) · [Changelog](FORK-CHANGELOG.md) · [Deployment](deploy/remote/windows/Integrated-Install.zh-CN.md) · [Issues](https://github.com/Iu-yang1/SkyRoof-Plus/issues)

Original SkyRoof is developed by Alex Shovkoplyas, VE3NEA. We preserve upstream attribution and acknowledge third-party projects and contributors.

[Upstream guide](https://ve3nea.github.io/SkyRoof/) · [Credits](docs/credits.md) · [GPL-3.0](LICENSE) · [SkyRoof Discussion Group](https://groups.google.com/g/skyroof)
