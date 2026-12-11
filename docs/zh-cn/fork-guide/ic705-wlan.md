# IC-705 原生 WLAN 配置 — v2.0.6

[English](../../fork-guide/ic705-wlan.md)

内置 SkyCAT 通过 Named Pipe 复用 Direct LAN 的认证 CI-V/音频会话，不独立连接电台。本页适用于 Standalone；Station Device 是替代方式。

## 电台设置

电脑与电台接入同一网络。MENU → SET → WLAN Set 启用 WLAN，选择 Station (Connect to Network)，记录实际 IPv4。Remote Settings 启用 Network Control，配置网络用户、密码及 UDP Control/Serial/Audio（默认 50001/50002/50003）。CI-V 地址 A4h。Connectors → WLAN AF/IF Output 初次选 AF；发射测试时 MOD Input 的 DATA OFF MOD、DATA MOD 设 WLAN，按 ALC 调整 WLAN MOD Level。 [Icom IC-705](https://www.icomjapan.com/lineup/products/IC-705/).

## SkyRoof

| 分类 | 设置 | 值 |
|---|---|---|
| Icom LAN Spectrum | Scope radio model | IC-705 |
| Icom LAN Spectrum | Scope source / control path | Direct LAN / Auto |
| Icom LAN Spectrum | Radio IPv4 address | 电台实际 IP |
| Icom LAN Spectrum | Direct LAN control port / CI-V LAN port | 50001 / 50002 |
| Icom LAN Spectrum | Direct LAN username / password | 电台网络账号 |
| Icom LAN Spectrum | Scope band | Main |
| CAT Control → Embedded SkyCAT | Enable Embedded SkyCAT / Radio Model | True / IC-705-wireless (30850) |
| CAT Control → Embedded SkyCAT | IC-705 Native WLAN (experimental) | True |
| CAT Control → Embedded SkyCAT | CI-V Serial Port | 无需设置 |
| CAT Control → RX CAT / TX CAT | Enabled / Use Embedded SkyCAT | True / True |
| Icom Direct LAN → Receive audio | AF Transmission (RX) / RX sample rate / codec | True / 48 kHz / LPCM 1ch 16bit |
| Icom Direct LAN → Receive audio | Speaker | 本机播放端点 |
| Icom Direct LAN → Transmit audio | MOD Transmission (TX) | 测试 TX 时启用 |
| Icom Direct LAN → Transmit audio | TX sample rate / codec | 48 kHz / LPCM 1ch 16bit |
| Icom Direct LAN → Transmit audio | Voice AGC | 数字模式关闭 |

**IP 只在 Icom LAN Spectrum 中配置。** 4532/4534/4535/4537/4538 是本地 SkyCAT 端口，不是电台网络端口。保存后打开 Icom LAN Spectrum，必要时点击 START。关闭其他竞争的 WLAN/RS-BA1 会话。

原生 AF 选择对应内部解码音频。若使用 IF，电台输出改 IF，在 IF-to-AF 选择 AuthenticatedLanIf、48 kS/s，AF 解码器接解调后音频而非原始 12 kHz IF。原生频谱或 AF 都不是宽带 IQ。

## Station

在 Device 选择原生 Icom LAN 后端，配置 SKYROOF_ICOM_LAN_HOST, SKYROOF_ICOM_LAN_PORT, SKYROOF_ICOM_LAN_USERNAME, SKYROOF_ICOM_LAN_PASSWORD, SKYROOF_ICOM_LAN_MODEL (optional IC-705), SKYROOF_ICOM_LAN_RX_RATE=48000, SKYROOF_ICOM_LAN_RX_CODEC=4, SKYROOF_ICOM_LAN_TX_RATE=48000. [台站入门](station-quickstart.md).

## 实机验收

先验证认证、双向频率与模式、MAIN 频谱、AF、仪表，右键 AF 滑块或标签选择硬件 AF Gain 并确认读回；再用假负载检查 PTT、TX 音频和重连后 RX。IC-705 单接收机半双工，每个支持频段三个固定边界预设；不得套用 IC-9700 SAT 双接收机行为。CI 模拟验证不等于真实 WLAN/RF 验收。

[实现记录](../../architecture/icom705-native-wlan-skycat.md)
