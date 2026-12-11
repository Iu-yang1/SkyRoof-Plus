# SkyRoof Plus

**语言：** [English](README.md) | 简体中文

<p align="center">
  <img src="docs/images/skyroof_icon.png" alt="SkyRoof Plus" width="112">
</p>

**综合性业余无线电与卫星地面站操作平台**

SkyRoof Plus 是面向业余卫星通信、弱信号通信、EME 与远程台站的 Windows 开源软件。基于 [VE3NEA/SkyRoof](https://github.com/VE3NEA/SkyRoof)，将卫星跟踪与 SDR 接收的原有桌面体验扩展为统一的轨道计算、信号处理、电台控制与台站操作平台，同时保留独立桌面工作方式。

[**下载最新版**](https://github.com/Iu-yang1/SkyRoof-Plus/releases/latest) · [English guide](docs/fork-guide/overview.md) · [中文指南](docs/zh-cn/fork-guide/overview.md) · [发行说明](RELEASE_NOTES.md) · [在线手册](https://iu-yang1.github.io/SkyRoof/)

**稳定基线: [v2.0.6](https://github.com/Iu-yang1/SkyRoof-Plus/releases/tag/v.2.0.6) — 2026-12-11.** Windows x64 · .NET 10 · GPL-3.0

## 运行方式

| 模式 | 适用场景 |
|---|---|
| 独立桌面 | 本地硬件，无需 Station 服务。 |
| 本机 Station / IPC | 台站电脑统一管理硬件，桌面通过本机 IPC 操作。 |
| 服务端工作台 / 远程客户端 | 电台所在电脑运行 Station，桌面本地或远程连接。 |
| Web 工作台 | 浏览器连接 Station Host，共享已支持的台站业务。 |

同一个桌面安装器支持不同运行方式。通过 Station 操作时，不需要每个客户端分别抢占同一电台。

## Fork 扩展功能

| 领域 | 新增或改进 |
|---|---|
| 轨道与频率 | Orekit / SGP.NET、TLE/OMM、可配置轨道来源及受支持的 JPL 星历；上下行独立基准校准、自定义转发器、双站 EME 光行时与多普勒。 |
| 频率跟踪 | RX AFC V4（Adaptive/Fast/Sensitive），支持 FM、CW 与可辨识 SSB 参考；CAT 与受支持的 IF 软件补偿；独立确认的自身回波 TX 校准。 |
| 电台集成 | 内置 SkyCAT、Hamlib、RS-BA1 共存、IC-9700 原生 LAN、IC-705 原生 WLAN、机型专属参数、CI-V 实际读回与 PTT 恢复。 |
| 信号处理 | SDR IQ、48 kS/s 实数 12 kHz IF、原生 AF、SSB/CW/FM 软件解调、录音、断流处理及外部音频路由。 |
| 频谱 | 在 SDR 瀑布之外增加 Icom 频谱、GPU/CPU 渲染、桌面 2D/3D、增量瀑布更新及多普勒历史频移。 |
| 数字通信与 CW | FT4、独立 Q65（AP/AVG、UTC 时隙与 EME 辅助）、Station 多模式数字业务、CW 多信号跟踪、DeepCW、宏与键控。 |
| SSTV 与遥测 | SSTV 收发工作台、模板及日志；卫星专用协议解析、IQ/IF 录制、离线回放、CRC/CFO/SNR 诊断及 ARICA-2 图像/消息业务。 |
| 台站操作 | Device/Station/DSP/Media/Host/Supervisor 多进程、共享桌面/Web 工作台、旋转器反馈、多航点 PARK、RC-3040S LAN、ONVIF 及外部日志同步。 |
| 界面与工程交付 | 中英文界面、主题、DPI/布局改善、配置持久化、自动化集成与安装升级回滚测试。 |

以上描述 Fork 的新增与改进，不将原有卫星跟踪、SDR 接收、通用遥测、SSTV/SSDV、FT4、日志和旋转器控制归为我们的原创功能。

## 快速开始

选择桌面或 Station 安装包，配置呼号、台站位置及实际硬件。先确认接收与频率读回，再用假负载检查 PTT 与发射音频。

[台站安装](docs/zh-cn/fork-guide/station-quickstart.md) · [IC-705 WLAN](docs/zh-cn/fork-guide/ic705-wlan.md) · [Q65 / EME 与遥测](docs/zh-cn/fork-guide/weak-signal-and-telemetry.md) · [AFC](docs/zh-cn/fork-guide/afc.md) · [CW](docs/zh-cn/users_guide/cw_console.md) · [SSTV](docs/zh-cn/fork-guide/sstv-console.md)

## 发行与验收

正式基线源码: [`7367a90`](https://github.com/Iu-yang1/SkyRoof-Plus/commit/7367a907cb249c9a60743b6cd3655427aa979e13). [集成发布](https://github.com/Iu-yang1/SkyRoof-Plus/actions/runs/48711102077) · [编译与测试](https://github.com/Iu-yang1/SkyRoof-Plus/actions/runs/48711102036) · [aislop](https://github.com/Iu-yang1/SkyRoof-Plus/actions/runs/48711102105) — 均已通过。

发行包含桌面、Station 安装器及 ZIP、SHA256SUMS.txt；安装器未签名。自动化验证不等于真实 RF 灵敏度、EME 通联、机械精度或公网实测。IC-705 单接收机/半双工；IC-905 与其他机型适配不代表全部功能等价。原生 WLAN/RF 与实验性卫星业务仍须实机确认。

## 构建与贡献

Windows + Visual Studio 2026 + .NET 10；克隆时包含子模块，或先执行 `git submodule update --init --recursive` 后构建 SkyRoof.sln。

[稳定基线](docs/architecture/release-baseline-v2.0.6.md) · [变更历史](FORK-CHANGELOG.md) · [部署](deploy/remote/windows/Integrated-Install.zh-CN.md) · [问题反馈](https://github.com/Iu-yang1/SkyRoof-Plus/issues)

原项目由 Alex Shovkoplyas（VE3NEA）开发，保留上游署名并感谢第三方项目及贡献者。

[上游用户手册](https://ve3nea.github.io/SkyRoof/) · [致谢](docs/credits.md) · [GPL-3.0](LICENSE) · [SkyRoof Discussion Group](https://groups.google.com/g/skyroof)
