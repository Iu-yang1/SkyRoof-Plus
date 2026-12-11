# SkyRoof Plus — 概览与安装

**语言：** [English](../../fork-guide/overview.md) | 简体中文

以 v2.0.6 为稳定基线，面向业余卫星、弱信号与远程台站。继承的基础功能可参考 [原用户手册](../../users_guide/overview.md).

## 选择运行方式

| 模式 | 用途 |
|---|---|
| 独立桌面 | 本地硬件，无需 Station 服务。 |
| 本机 Station / IPC | 台站电脑统一管理硬件，桌面通过本机 IPC 操作。 |
| 服务端工作台 / 远程客户端 | 电台所在电脑运行 Station，桌面本地或远程连接。 |
| Web 工作台 | 浏览器连接 Station Host，共享已支持的台站业务。 |

[安装与台站配置](station-quickstart.md) · [下载](../../download.md)

## 业务指南

| 领域 | 指南 |
|---|---|
| 轨道与调谐 | [卫星数据](satellite-data-and-tuning.md) · [Orekit](../users_guide/orekit-orbit-engine.md) |
| 电台与信号源 | [IC-705 WLAN](ic705-wlan.md) · [SkyCAT](embedded-skycat.md) · [IC-9700/FT4](radio-and-ft4.md) · [IF→AF](if-af-test.md) |
| 频率与频谱 | [AFC](afc.md) · [频谱](spectrum.md) |
| 通信与遥测 | [Q65/EME](weak-signal-and-telemetry.md) · [CW](../users_guide/cw_console.md) · [SSTV](sstv-console.md) · [遥测与回放](telemetry-if-af.md) |
| 台站设备 | [旋转器](rotator-and-ui.md) · [ONVIF](onvif-camera.md) |

SDR IQ、12 kHz 实数 IF、解调后的 AF 和 Icom 频谱帧是不同信号域。不要将原生频谱当作 IQ。底层 CAT 或认证网络会话由一个所有者管理；Station 已连接电台时不要另开独立 Direct LAN。

CI 已通过，真实射频、固件兼容、机械运动、公网和卫星业务仍需实机验收。旧页面保留历史实现说明，当前配置以新版指南与发行记录为准。

[稳定基线](../../architecture/release-baseline-v2.0.6.md) · [发行说明](https://github.com/Iu-yang1/SkyRoof-Plus/blob/v.2.0.6/RELEASE_NOTES.md)
