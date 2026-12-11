# IC-9700 原生频谱与瀑布

**2.x 更新：** 已包含 IC-705 WLAN 机型适配、IC-9700 原生 LAN、GPU/CPU 渲染及桌面 2D/3D。IC-705 见[配置指南](ic705-wlan.md)，下方 IC-9700 示例不直接套用其他机型；频谱帧不是 IQ。


**语言：** [English](../../fork-guide/spectrum.md) | 简体中文

fork 新增可停靠的 **Icom LAN Spectrum** 面板，与原来的 SDR 宽带瀑布独立。它接收 IC-9700 的 CI-V **`27 00`** 频谱帧，完整扫描通常为 **475 点**，显示频谱曲线、瀑布、频率标记、峰值保持、平均和显示调节。它不是 SDR 基带采样，也不能代替接收机解调。

通过程序的面板/窗口菜单打开 **Icom LAN Spectrum**，先在 **Tools → Settings → Icom LAN Spectrum** 配置数据源。

## v.1.69 设置菜单中文化（Direct LAN / TX 音频）

在 **Tools → Settings** 的语言选择栏切换至 **简体中文**，展开 **ICOM Direct LAN 音频与仪表**。本次同时汉化设置项名称、悬停/选中时的底部帮助说明以及子项目摘要；英文模式仍保留原英文名称，配置文件键名不变。

| 中文菜单项 | 英文设置项 | 默认值 |
|---|---|---|
| 接收扬声器播放缓冲 (ms) | RX speaker playback buffer | 120 ms |
| 发射网络预缓冲 (ms) | TX network prebuffer | 150 ms |
| 发射麦克风采集缓冲 (ms) | TX microphone capture buffer | 150 ms |
| 发射软件抖动预填充 (ms) | TX software jitter prefill | 60 ms |
| 发射软件抖动缓冲上限 (ms) | TX software jitter maximum | 250 ms |
| 麦克风增益 (%) | Microphone gain | 100% |
| 自动选择电台 LAN 调制输入 | Auto select LAN MOD input | 开启 |
| 发射语音 AGC → 启用语音 AGC | Voice AGC → Enable voice AGC | 关闭 |
| AGC 目标均方根电平 / 最大补偿增益 | Target RMS / Maximum gain | −18 dBFS / +12 dB |
| AGC 噪声门限 / 启动 / 恢复 / 峰值上限 | Noise floor / Attack / Release / Peak ceiling | −48 dBFS / 40 ms / 450 ms / −3 dBFS |

在 **ICOM LAN 频谱** 中，**SkyCAT 频谱控制 CAT TCP 端口（4532）** 与 **SkyCAT 频谱 TCP 端口（4535）** 是两项不同设置；前者发送 MODE/SPAN/REF 控制，后者接收波形。

**特别说明：** TX AGC 默认关闭，FT4/FT8/Q65 等数字调制建议保持关闭。自动选择 LAN MOD 输入只有在 CAT PTT 确认处于发射状态、并且本机近期发送了 TX PCM 时才修改电台设置；该修改在断开软件后可能继续保留。底栏的 MIC dBFS 仅是本机 PCM 电平，不证明电台已经产生射频调制；应结合前面板 ALC/PO 和调制源回读。更详细的音频设置见 [Direct LAN 音频与仪表分析](../../architecture/icom-direct-lan-audio-meters.zh-CN.md)。

## 频谱来源与写入控制链分开选择

| Scope source | 依赖 | 实际行为 |
|---|---|---|
| **SkyCat** | SkyCAT 的 `127.0.0.1:4535` 原生二进制频谱流；有效 CI-V 链路 | 直接复用 SkyCAT 当前串口流，不另建 IC-9700 LAN 会话 |
| **RsBa1** | RS-BA1 已开启、LAN 上有 CI-V 数据、WinDivert、相应权限 | **被动抓取** RS-BA1 现有 UDP 会话，不登录电台；关闭 RS-BA1 或它的频谱窗口后，数据可能停止 |
| **DirectLan** | 电台 IP、LAN 账号密码及空闲会话资源 | **实验性独立鉴权客户端**，只能手动启动，可能与现有 RS-BA1 会话冲突 |

**Scope control path** 是另外一个选项：`Auto`、`SkyCat`、`DirectLan`、`ReadOnly`。Auto 会按来源选择控制路径，但 **Auto + 被动 RS-BA1 通常是只读**。希望被动接收 RS-BA1 频谱，同时用 SkyCAT 改变频谱模式时，需要将 control path 显式设成 **SkyCat** 并保持 CAT 连接。`ReadOnly` 完全不写入频谱控制指令。

**RS-BA1 与 SkyRoof 并行时推荐：** `Source = RsBa1`，`Control path = SkyCat`（前提是 SkyCAT 已连接且支持对应 CI-V scope 指令）。没有可用控制通道就维持只读。**不要仅为了提高帧率启动实验性 Direct LAN 争用会话**。

### 独立的 SkyCAT 频谱控制连接

**频谱数据 TCP/4535 只负责接收波形，不负责 MODE/SPAN 等寄存器控制。**
当 SkyRoof 的卫星 RX/TX CAT 已使用 SkyCAT 时，频谱控制继续复用原有
CAT 引擎；否则现在会另外建立一条**仅用于频谱设置**的 SkyCAT 本地
CAT TCP 连接，默认 `127.0.0.1:4532`。此端口可在 **SkyCAT CAT control
TCP port** 中调整；内嵌 SkyCAT 自动使用其 Main CAT TCP Port。
该客户端只发送 `U SCOPE_*` 及频谱输出控制，不发送电台工作频率、
发射模式或 PTT 指令，并通过寄存器真实回读确认设置。

如果 MODE/SPAN 仍呈灰色，请打开「诊断」查看 **Scope write backend**、
**SkyCAT scope-only CAT TCP**、**last error** 和接收机目标。确保配置的是
SkyCAT **主 CAT 端口**，不是波形端口 4535。在 AUTO 未收到波形、同时
也未取得真实 `SELECT` 回读时，可先手动选择 MAIN 或 SUB，明确控制对象。
这里的 MODE/SPAN 调节的是**频谱仪显示模式和频率跨度**，不是
SSB/FM 接收机的 IF 滤波器带宽。

## 按频谱来源动态显示设置项

**Icom LAN Spectrum** 设置页会根据 **Scope source** 和
**Scope control path** 立即更新可见的参数：

- **SkyCat：** 显示 SkyCAT 频谱 TCP 端口及原生 LAN 辅助捕获可选的
  电台 IPv4 过滤地址；隐藏 RS-BA1 CI-V 端口和 Direct LAN 登录信息。
- **RsBa1：** 显示被动捕获的 CI-V UDP 端口和可选电台 IPv4 地址；
  隐藏 SkyCAT 频谱流端口及 Direct LAN 登录信息。
- **DirectLan：** 显示电台 IPv4、CI-V UDP 端口、控制端口、
  用户名、密码和客户端名称。由于 Direct LAN 实验模式必须手动启动，
  不显示 Auto start。
- 当 **Scope control path = DirectLan** 被单独选中时，即使
  波形来源不是 DirectLan，也仍显示其连接参数；控制链和波形源是独立设置。

此改动只影响 PropertyGrid 的呈现，不会删除或重置当前隐藏的配置。
频谱接收机选择、通带估算、瀑布、平均和平滑等通用选项始终保留。

## 频谱控制和显示

新版面板提供本地瀑布与曲线分割比例、缩放、hold/peak hold 与清除，及：

- MAIN/SUB/Auto 波形选取；
- CENTER、FIXED、SCROLL 范围模式、span、边界组和参考电平；
- 扫描速度、VBW、TX 时频谱、CENTER 标记参考等（以电台实际支持为准）；
- 本地平均/平滑、瀑布亮度/对比度/色表/历史行数；
- 与 CAT 状态相关的频率标记和鼠标调谐。

频谱状态采用**增量读回**：每个 CAT 周期只查询一项并验证答复，允许个别不支持的寄存器缺失而保留其他已确认字段，避免长时间占用与 PTT 共用的命令锁。某次读回失败不能表示所有选项都已成功同步；界面可能显示正在同步或只读。

**界面 FPS 不等于电台完整扫描 FPS。** RS-BA1 LAN 可能把 475 点 `27 00` 一次性发送，而虚拟 COM 可能将一个扫描拆成多条消息；程序集兼容不同形式，但不保证恒定帧率。

## WinDivert 与管理员权限

RS-BA1 被动捕获需要兼容的 **WinDivert DLL/驱动**及管理员权限。构建/安装链采用 **WinDivert 2.2.2 x64**。重装时 `WinDivert64.sys` 可能已由某程序加载；不要随意删除正在使用的驱动或盲目结束 RS-BA1。请使用受支持的同版本复用方案，或先正常关闭依赖程序再替换。

常见三种不同故障：

1. 关闭 RS-BA1 频谱或会话后，不再有被动扫描帧；
2. SkyCAT 普通 CAT 可用，但原生 `4535` 频谱没有有效数据；
3. 已经显示频谱，但 scope control path 处于只读或者电台拒绝写入。

**Direct LAN 目前仅限实验验证**；即使凭据在设置文件中受到保护，也不要在公开 Issue 上传未经脱敏的登录信息或原始鉴权网络报文。

更多：[SkyCAT](https://iu-yang1.github.io/SkyCAT/zh-cn/skycatd.html) · [原 SDR 瀑布](../../users_guide/waterfall_display.md)。


### 频谱控制确认：50 kHz 带宽、模式、REF、SPEED、VBW

Icom LAN Spectrum 的波形取自电台接收的 CI-V `27 00` 帧。
**控制命令成功进入发送队列，不代表电台已经执行。** 旧版每接收一帧
频谱都会用原有几何参数立即覆盖 Span 下拉框，因此选择 50 kHz 后，
若电台仍报告 25 kHz，界面便会立即跳回 25 kHz。

现在为 MAIN 和 SUB 分别记录**待确认设置**。模式和 Span 在收到电台
对应的 `27 00` 帧（或一致的寄存器回读）之前保持用户请求的值；
旁边的频率几何文字仍展示电台**实际报告**的跨度，并以 `pending`
提示未确认。REF、扫频速度、VBW 与固定边界 EDGE 也不会被到达较晚
的旧回读立刻覆盖。HOLD、PEAK、瀑布、AVG、SMOOTH、ZOOM
则属于本地绘制控制，不需要发送这些电台设置命令。

如果 **20 秒**内未获得对应的实际设备确认，待确认状态会过期：
模式和 Span 恢复显示无线电实际报告的状态，同时请求 SkyCAT
重新读取电台寄存器。Spectrum Diagnostics 中还可查看当前
待确认设置数量。停止/重启采集、切换控制后端或音频/频谱来源时，
会清除旧会话的待确认状态。

**重要限制：** 被动抓取 RS-BA1 波形本身不能向电台写入设置。
若使用 RS-BA1 被动数据，需要到 Settings 将 **Scope control path**
显式设置为 **SkyCAT**，并确保 SkyCAT 控制后端在线。
如仍然无法修改，应进一步检查 SkyCAT 发送日志以及电台实际回读。
Direct LAN 控制仍为实验性路径，不能将写入排队等同于执行成功。


### LAN 频谱下拉框稳定性和 UI 帧合并

原有 Icom LAN Spectrum 频谱在接收每一帧 `27 00` 波形时，
都会同时刷新 WinForms MODE、SPAN/EDGE、SPEED、VBW 等电台设置
控件；频谱接近 30 FPS 时，这会不断抢占展开的下拉菜单，
使鼠标悬停在 **100 kHz** 时又跳回 **25 kHz**。

现已改为**最多只保留一个待处理的 UI 频谱回调**，UI 忙时使用
最新波形，跳过旧帧而不积压。只有电台频谱模式、中心频率或跨度的
几何信息确实变化，才立即更新相应控件；500 ms 状态轮询保留。
鼠标展开菜单、键盘焦点停留在选项框时，不允许设备旧状态改写
用户正在选择的 MODE、SPAN/EDGE、FAST/MID/SLOW、VBW。
仅在 `SelectionChangeCommitted`（用户正式选择）时发出
CI-V 写入命令，而不是响应后台 SelectedIndex 改动。REF
数值框在编辑期间也不会被旧回读抢占。

先前的“命令已排队 ≠ 电台已确认”机制仍然生效。如果选择后
经过 20 秒仍恢复旧带宽，应进一步查询 SkyCAT 控制命令及
电台实际 CI-V 回读，而不是认定 UI 选择成功。Spectrum
Diagnostics 会显示被合并的旧波形帧计数及待确认控制数量。
这种调整只针对 UI 调度和状态同步，不改变 Icom LAN 原有
475 点频谱数据和 RS-BA1 / SkyCAT / Direct LAN 传输能力。


### 红色 RX 接收通带：模式滤波器宽度与缩放

LAN 频谱中的红色阴影用于**估算 IC-9700 的接收 IF 滤波器通带**，
此前错误地直接复用了 SkyRoof 独立 SDR 解调器 `Slicer` 的
`GetBandwidth` / `GetModeOffset`：SSB 固定为 2.8 kHz、
SSB-D 固定为 5 kHz、CW 500 Hz、FM 为 16 kHz，而 FM-D
甚至可能被绘制成 48 kHz。这些值并不能代表真实 IC-9700
当前使用的 IF 滤波器。

现在根据 IC-9700 的名义滤波器带宽估算，且对 USB、LSB
使用正确的正负边带位置：

| SkyRoof 模式 | 默认估算宽度 | 相对电台显示频率的范围 |
| --- | ---: | --- |
| USB | 2.4 kHz | +300 ～ +2700 Hz |
| LSB | 2.4 kHz | -2700 ～ -300 Hz |
| USB-D | 1.2 kHz | +900 ～ +2100 Hz |
| LSB-D | 1.2 kHz | -2100 ～ -900 Hz |
| CW | 500 Hz | 以调谐频率为中心 |
| FM / FM-D | 15 kHz | 以调谐频率为中心 |

**这里是估算值，不是实时滤波器回读。** IC-9700 的
FIL1/FIL2/FIL3、自定义 BW、Twin PBT、IF Shift 和 CW Pitch
都会改变实际接收通带；CI-V `27 00` 波形并不包含完整的这些
信息。SkyRoof 当前 `Slicer.Mode` 仅包含表中的七种模式，
AM、RTTY、DV、DD 等尚不能通过该叠层接口识别，因此不会
凭空假设并绘制这些模式的精确接收通带。

你可以在 LAN Spectrum 的 **Settings** 中调整
`Estimated RX ... filter width (Hz)` 四项，使红色区域宽度
与实际电台上显示的滤波器 BW 对应。这**仅影响本地显示**，
并不会向电台发送任何修改 IF 滤波器的 CI-V 命令。

修复后的映射与频谱曲线、刻度、缩放和点击调谐共用相同的
Span、CENTER/FIXED 几何、Zoom 与变频器频率偏移；
超出视野的红色区域不会留下错误的单像素色块。
测试覆盖 USB/LSB 方向、25/50/100 kHz 及多倍 Zoom。


### CI-V 27 00 完整扫频与分段更新的连续性

IC-9700 的 475 点频谱既可能由单个完整 CI-V 帧提供，
也可能由多个分段拼成。上方实时频谱线可以按**部分分段**
刷新，但瀑布图必须在收到**完整扫频**后才能追加一行。

以前的“只保留最新帧”UI 邮箱对 MAIN/SUB 各只存一帧。
如果一帧完整扫频尚未绘制，下一轮部分数据便先抵达，
后者会覆盖已完成的整帧。于是频谱线仍然连续，但瀑布
会漏行、保留旧图像。每 500 ms 的状态轮询曾还有一次
绕过邮箱的直接绘制：它可能先提交时间更晚的部分帧，
导致前面完整帧被时间戳检查拒绝。

现在每个接收机分别保留**最近一帧完整扫频和随后
一帧部分更新**。整个 UI 仍然最多只排队一个回调，
一次最多处理 MAIN/SUB 合计四帧，避免积压。
状态轮询的回退路径也经过同一个有序邮箱，保持原有
MAIN/SUB 选择与来源切换行为。

状态栏现在分别显示 `upd/s`（全部频谱更新率）
和 `WF/s`（真正交付给瀑布的完整 475 点扫频行数）。
Diagnostics 同时报告设备接收的完整扫频率，便于区分
接收链漏帧与 UI 绘制路径漏帧。Diagnostics 另行统计 UI 忙时被合并
覆盖的完整扫频数量。`Seq skips` 是外层
传输序列号缺口，**不能直接理解为丢失了同样数量的
完整瀑布帧**。

白黄色强信号或拖尾也可能来自真实的历史发射信号，
不宜单凭颜色判断 CI-V 数据损坏。本次只修复扫频历史
丢帧与时序，不修改电台幅度采样或随意压暗瀑布颜色。
进一步比较请让 SkyRoof 和 RS-BA1 处于相同频率、
Span、接收机及采样时刻。


## 快速多普勒变化下的瀑布频率映射

旧实现可能在频谱消息尚未组成完整 sweep 时就按新的频率坐标平移整个历史瀑布，导致大块矩形拖影。现在仅由完整扫描更新历史坐标；发生较大快速调谐跳变时直接清理不再可靠的旧历史，并在绝对 RF 坐标变化时重置 AVG 累计。此改动主要保证频率映射正确性、减少部分扫描阶段的重复工作，并不等于已经实测提高 FPS；完整 LAN 扫描帧率仍取决于设备和传输。

## LAN Spectrum 双层工具栏与精简状态区

工具栏改为固定的两排（**电台 / 显示**），不会再将 ZOOM
标签与其选择框拆到不同的行，也不会因自动换行挤压瀑布图区。
在窄 Dock 面板内，控件、字体和横向间距按宽度等比缩放；
**不启用滚动条、不隐藏波段/模式/跨度、REF 等关键操作**。

“电台”排包含 AUTO/MAIN/SUB、CENTER/FIXED/SCROLL、SPAN/EDGE、
EDGE 预设编辑、REF、扫描速度和 VBW，可能产生真实 CI-V 设置写入。
“显示”排包含 **启动/停止**、**清空**、HOLD、PEAK、WF、
AVG、**平滑**、**缩放**、**同步**、**设置**，保留原有事件和读回逻辑。
Tooltip 解释每个缩写的作用以及是否会写入电台。

面板底部保持两条紧凑信息：第一条保留操作反馈或错误提示
（过长时截断但不自动换行），第二条显示当前数据来源、
真实瀑布帧率和 CAT 控制状态。
状态区明确区分 **只读、后端未连接、待同步、等待电台确认、
操作超时、已同步**。发送 CAT 命令不代表设备已确认；
只有匹配实际读回后才显示“已同步”。

**诊断**按钮、状态信息右键菜单与双击入口继续提供原始
IP/端口、CI-V 队列、传输序列缺口、475 bins、真实波形更新率、
瀑布交付率及详细错误信息。累积的 Seq skips 不会再占用日常
状态栏，也不能直接等同于完整 Sweep 丢失数量。

工具栏颜色根据 SkyRoof 启动时的 System、Light、Dark 和
GitHub Light/Dark 等主题选择；内层频谱继续保持原有
RS-BA1 风格暗色仪表配色。此项重构不修改
`IcomLanSpectrumCapture`、`IcomScopeAssembler`、HOLD、
FrameMailbox、瀑布图时间映射或 CAT/PTT/Doppler 控制。

## 无需 RS-BA1 的原生高速 LAN 频谱

SkyRoof-Plus 可使用 `Icom LAN Spectrum → Source = DirectLan` 自行建立 Icom LAN/WLAN 认证会话。**不需要启动 RS-BA1，也不需要 WinDivert**。它通过控制端口（通常 UDP/50001）完成认证和媒体流授权，再通过协商得到的 CI-V 数据端口（通常 UDP/50002）接收无线电自己发出的 `27 00` 频谱数据。

根据 Icom IC-9700 CI-V Reference Guide 第 25–26 页，LAN 通常每次发送一整行 **475 个幅度点**（division maximum = 01），而 USB CI-V 通常分为 11 段。发送 `27 10 01`、`27 11 01` 开启 Scope 输出后，电台主动产生频谱流；不应轮询 `27 00` 来人为提高 FPS。实测帧率取决于电台硬件设置、链路质量及接收/绘制开销。

### 配置

1. 电台已启用网络远控，知道电台的 IP、用户名、密码；尽量使用有线网络连接 IC-9700 / IC-905。
2. SkyRoof `Tools → Settings → Icom LAN Spectrum`：正确选择 `Scope radio model`；`Scope source = DirectLan`；填写 `Radio IPv4 address`、`Direct LAN username` / `password`（默认控制端口 50001）。此配置与独立的 CAT/PTT 后端配置互不替代。
3. `Native LAN FAST sweep = true`（默认）：仅在**手动启动 Direct LAN** 时发送一次 `27 1A MAIN FAST`；IC-9700 同时向 SUB 发送。该操作会**改变电台自身的扫描速度设置**；取消勾选则完全尊重当前电台前面板设置。不会反复强制恢复 FAST。
4. 打开 `Icom LAN Spectrum` 面板并点击 `START`。不需要启动 RS-BA1，不需要 RS-BA1 Remote Utility 及其频谱窗口。
5. 在 Diagnostics 对照 `Complete sweeps/s` / `upd/s`（电台解码端），`WF/s`（WinForms 实际交付的完整行数）、`Native RX ingress pending/dropped`、`Native CI-V transport ...` 等指标，以区分电台输出速度、网络收包、解码及显示性能。

### 本迭代的高帧率改进

- 将 UDP 收包与 CI-V/Scope 组帧拆成**独立的收包任务与单线程解码队列**。有界队列最多 256 个 CI-V 数据块，高峰时记录丢弃数，网络收包不再同步等待 UI 及 475-bin 解析。
- 将 CI-V UDP socket 接收缓冲区提升至 **1 MiB**，降低短时间线程调度抖动造成的内核收包丢失。
- 在完整的授权会话中按实际远端/本地 SID 关联接收数据；按独立的 16-bit **outer transport sequence** 去重并记录前向跳号、乱序。所有 type=0 的 idle/open-close 数据包均进入序列统计，避免把正常 idle 误判为丢包。**这里尚未实现发起远端重传请求**；跳号只是诊断，不能等同于丢失的完整频谱行数。
- 不再每隔 5 秒无条件写入 `27 10/11`。当超过 8 秒未重新开启输出，且 2 秒内没有完成的有效波形时，才重发最小 Scope 输出开启命令。不在恢复过程中改动频宽、频谱模式、REF 等用户设置。
- UI 邮箱仍最多安排一个待执行 WinForms 回调，但可缓存每个接收机最近 **12 行完整频谱**，而非仅一行；回调按时间顺序刷新瀑布。严重 UI 卡顿时只保留最新行并记录真实丢弃计数，避免无限排队。

### 验收边界

新增自动化测试覆盖 30 行 475-bin 连续数据突发、256 包限长、音频/频谱收包隔离、序号回绕/重复/乱序、单/双接收机 FAST 命令、定时恢复及旧 UI 邮箱默认行为。**这些是协议和软件测试，不是实机测得的 30 FPS**。

如果 Direct LAN 认证失败或 `Complete sweeps/s` 为 0，需要导出 *去除凭证* 的日志（网络连接状态、CI-V 远端端口、Scope 帧率和失效计数），并与同配置下 RS-BA1 的原生帧率比较，才能判断是否还有 Icom 固件或 RS-BA1 协议差异。不可凭空宣称硬件输出能够达到固定 FPS。

官方协议参考：Icom [IC-9700 CI-V Reference Guide](https://www.icomfrance.com/uploads/files/produit/not-IC-9700_ENG_CI-V_3a-en.pdf)（第 25–26 页）和 [wfview Icom LAN 实现](https://wfview.org/)；RS-BA1 UDP 握手及音频会话属于第三方逆向协议，参见 [Rafe 协议研究](https://patrick.lidstone.net/wiki/rsba1-protocol/)。

