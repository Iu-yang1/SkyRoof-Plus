# Install and operate SkyRoof Plus 2.x

[简体中文](../zh-cn/fork-guide/station-quickstart.md)

Use [v2.0.6](https://github.com/Iu-yang1/SkyRoof-Plus/releases/tag/v.2.0.6). Windows x64 · .NET 10 Desktop Runtime (Desktop) · .NET 10 Runtime / ASP.NET Core 10 Runtime / PowerShell 7 (Station).

| Asset | Use |
|---|---|
| `SkyRoofSetup.exe` | Desktop / Standalone / remote client |
| `SkyRoof-Remote-Station-Setup.exe` | Station service + Web Host |
| `SkyRoof-2.0.6-Integrated-win-x64.zip` | Both installers, same revision |
| `SkyRoof-2.0.6-Station-win-x64.zip` | Independent station distribution |
| `SHA256SUMS.txt` | Distribution integrity |

Installers are unsigned; verify SHA256SUMS.txt. Standalone needs only the desktop installer; configure callsign, grid and hardware in Tools → Settings.

## Station setup

1. Install Station; install Desktop as well if local operation is desired.
2. Open SkyRoof Remote Settings from Start, select Server workspace, set Station ID (example alpha), IPC pipe (skyroof-alpha-station) and Web origin (http://127.0.0.1:8076).
3. Open the installed Supervisor JSON as administrator; configure Device backend, radio, rotator and Host bootstrap administrator credentials (password at least 12 characters). Authorize the actual Windows operator account if needed.
4. Save configuration and mode, start SkyRoofRemote-alpha, use TEST CONNECTION and http://127.0.0.1:8076/health/ready, then open Desktop or Web.
5. For remote Desktop, create a Desktop Access token in Web, select Remote client (HTTPS / HTTP2), enter Station ID and origin, restart and authenticate.

Host defaults to loopback Web 8076 and gRPC 8077. Use HTTPS proxy deployment for WAN; do not expose raw h2c or unauthenticated CAT. Back up SQLite, target groups and configuration before upgrading; never overwrite running service directories. Do not open standalone hardware sessions when Station owns devices.

[Full deployment, logging and upgrade guide (Chinese)](https://github.com/Iu-yang1/SkyRoof-Plus/blob/v.2.0.6/deploy/remote/windows/Integrated-Install.zh-CN.md) · [IC-705 WLAN](ic705-wlan.md)
