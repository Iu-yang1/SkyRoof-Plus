# SkyRoof Plus 2.x 安装与台站入门

[English](../../fork-guide/station-quickstart.md)

使用 [v2.0.6](https://github.com/Iu-yang1/SkyRoof-Plus/releases/tag/v.2.0.6). Windows x64 · .NET 10 Desktop Runtime (桌面) · .NET 10 Runtime / ASP.NET Core 10 Runtime / PowerShell 7 (Station).

| 发行资产 | 用途 |
|---|---|
| `SkyRoofSetup.exe` | 桌面 / 独立及远程客户端 |
| `SkyRoof-Remote-Station-Setup.exe` | Station 服务与 Web Host |
| `SkyRoof-2.0.6-Integrated-win-x64.zip` | 同源提交的两种安装器 |
| `SkyRoof-2.0.6-Station-win-x64.zip` | 独立台站包 |
| `SHA256SUMS.txt` | 发行哈希校验 |

安装器未签名，按 SHA256SUMS.txt 校验。独立模式只需桌面安装器，在 Tools → Settings 配置呼号、网格与实际硬件。

## Station 安装步骤

1. 安装 Station 安装器；需要本机操作时再装桌面程序。
2. 从开始菜单打开 SkyRoof Remote Settings，选 Server workspace，配置 Station ID（示例 alpha）、IPC pipe（skyroof-alpha-station）和 Web origin（http://127.0.0.1:8076）。
3. 管理员打开已安装的 Supervisor JSON，设置 Device 后端、电台、旋转器及 Host 初始管理员凭据（密码至少 12 字符）。必要时授权实际 Windows 操作员账户。
4. 保存配置和运行模式，启动 SkyRoofRemote-alpha 服务，使用 TEST CONNECTION 和 http://127.0.0.1:8076/health/ready 检查，再打开桌面或 Web 登录。
5. 远程桌面在 Web 创建 Desktop Access 令牌，选择 Remote client (HTTPS / HTTP2)，填写对应 Station ID、origin，重启登录。

Host 默认回环 Web 8076 与 gRPC 8077；公网接入采用 HTTPS 反向代理，避免暴露 h2c 或无认证 CAT。升级前备份 SQLite、目标组和配置，不覆盖运行中服务目录。Station 接管硬件时不要启动独立桌面电台连接。

[完整部署、日志与升级](https://github.com/Iu-yang1/SkyRoof-Plus/blob/v.2.0.6/deploy/remote/windows/Integrated-Install.zh-CN.md) · [IC-705 WLAN](ic705-wlan.md)
