# SkyRoof Plus — overview and installation

**Language:** English | [简体中文](../zh-cn/fork-guide/overview.md)

The stable baseline is v2.0.6, for satellite, weak-signal and remote-station operation. For inherited features see [original user guide](../users_guide/overview.md).

## Choose a mode

| Mode | Use |
|---|---|
| Standalone | Local hardware, no Station service required. |
| Local Station / IPC | One station computer owns hardware; Desktop controls it locally. |
| Server workspace / Remote client | Station at the radio site, Desktop connects locally or remotely. |
| Web workspace | Browser connects to Station Host; shared supported station operations. |

[Installation and station setup](station-quickstart.md) · [Download](../download.md)

## Operator guides

| Topic | Guide |
|---|---|
| Orbit & tuning | [Satellite data](satellite-data-and-tuning.md) · [Orekit](../users_guide/orekit-orbit-engine.md) |
| Radio & signal paths | [IC-705 WLAN](ic705-wlan.md) · [SkyCAT](embedded-skycat.md) · [IC-9700/FT4](radio-and-ft4.md) · [IF→AF](if-af-test.md) |
| Frequency & spectrum | [AFC](afc.md) · [Spectrum](spectrum.md) |
| Digital & telemetry | [Q65/EME](weak-signal-and-telemetry.md) · [CW](../users_guide/cw_console.md) · [SSTV](sstv-console.md) · [Telemetry replay](telemetry-if-af.md) |
| Station equipment | [Rotator](rotator-and-ui.md) · [ONVIF](onvif-camera.md) |

SDR IQ, real 12-kHz IF, demodulated AF and Icom scope frames are distinct signal domains. Scope samples are not IQ. One owner arbitrates the physical CAT or authenticated network session; do not open standalone Direct LAN when Station owns the radio.

CI passed; RF, firmware compatibility, mechanical movement, WAN and satellite services still need field acceptance. Older pages preserve implementation history; use the current setup guides and release notes for 2.x operation.

[Stable baseline](../architecture/release-baseline-v2.0.6.md) · [Release notes](https://github.com/Iu-yang1/SkyRoof-Plus/blob/v.2.0.6/RELEASE_NOTES.md)
