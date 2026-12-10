# **SkyRoof Q65 Console V2 完整重构实施计划**

**目标版本：SkyRoof Plus V2.0.5**\
**开发分支：**`feature/q65-console-v2`\
**设计基线：WSJT-X Q65 操作布局 + SkyRoof FT4 原生交互 + Orekit EME 后端**

本计划整合此前两版方案，以最后确认的 WSJT-X 风格布局为最终 UI 基准，保留此前合理的架构重构、功能增强、性能优化和验收要求。

## **1. 项目目标与实施原则**

将当前 Q65 RX/TX 工程验证面板重构为一套能够独立完成弱信号通信及 EME 通联的专业数字通信工作台。

| 设计维度  | 最终决定                          |
| ----- | ----------------------------- |
| UI 布局 | WSJT-X Q65 风格                 |
| 窗口体系  | SkyRoof 原生 DockContent        |
| 操作逻辑  | WSJT-X 为主，兼容 SkyRoof FT4 操作习惯 |
| 编解码器  | 现有 MFSK FT4/Q65 后端            |
| 天文计算  | Orekit 双站月面光行时模型              |
| 电台控制  | 现有 CAT Control Engine         |
| 音频系统  | SDR AF / WASAPI               |
| 多语言   | SkyRoof 全局中英文资源系统             |
| 主题    | 跟随 SkyRoof 全局主题               |
| 日志    | 接入现有 QSO 日志系统                 |
| 交付范围  | P0～P2                         |

不重新开发已经具备的编解码、PTT、轨道和定时发射算法。对现有实现中发现的具体缺陷进行修复，但不为重构引入不必要的功能限制。

离线遥测工作台维持 V2.0.4 已认可的设计，不属于本次重构范围。

## **2. 最终 UI 设计**

### **2.1 Q65 Console 主窗口**

最终主窗口设计基准。通联消息及频率为布局演示数据。

主窗口采用传统 WSJT-X Q65 双解码区及底部三列操作台，不采用卡片式仪表盘布局。

| 区域     | 功能                                                                 |
| ------ | ------------------------------------------------------------------ |
| 顶部菜单   | 文件、配置、视图、解码、保存、工具、帮助                                               |
| 左侧解码窗口 | Band Activity（RX / AVG 合并）                                    |
| 右侧解码窗口 | RX Frequency（当前 RX AF ± 容差，含 TX）                           |
| 中间工具栏  | Log QSO、Stop、Monitor、Erase、Clear Avg、Decode、Enable TX、Halt TX、Tune |
| 左下控制区  | RF 频率、波段、电平、DX Call、DX Grid、UTC                                    |
| 中下控制区  | RX/TX AF、F Tol、Report、T/R、Submode、AP、AVG、Auto Seq                  |
| 右下控制区  | Generate Std Msgs、Tx1～Tx6、Next TX                                  |
| 底部状态栏  | 收发状态、当前模式、设备状态、发送消息、UTC 时隙进度                                       |

### **2.2 Wide Graph 窗口**

独立 Wide Graph，参考 WSJT-X 的频率标尺、瀑布和频谱组织方式。

功能要求：

- Bins/Pixel、Start Hz、N Avg、Palette、Flatten、Spec %。
- 当前频谱与累计频谱切换。
- RX/TX 频率标记、Q65 实际波形占用范围、解码频率容差。
- UTC 时隙分隔线、解码消息关联及历史缓存。
- Q65 Sync 曲线在原生后端能够提供真实同步检测数据时实现。

频谱显示平均和 Q65 AVG 消息平均必须是两套独立状态，不能相互影响。

### **2.3 Astronomical Data 窗口**

**Q65 — Astronomical Data**

Orekit

2026-12-10　04:25:32 UTC

**Moon / 本台**

Az

170.0°

El

31.4°

SelfDop

+142.2 Hz

Delay

2.686 s

Range

402611 km

**DX / 对方**

Call

HB9Q

Grid

JN47

DxAz

—

DxEl

—

DxDop

—

**Doppler Tracking**

None

Nominal CAT

Full Doppler to DX Grid

Own Echo

Constant Frequency on Moon

On DX Echo

Call DX

Sked frequency

**432.080000 MHz**

CAT RX

432.080142 MHz

CAT TX

432.079858 MHz

交互布局原型。数值为固定演示数据，不随选项计算实际多普勒。

天文窗口应提供本台与 DX 月球位置、双站路径时延、多普勒补偿、共同月面窗口、CAT 目标频率与实际读回、星历及 EOP 数据质量。

### **2.4 整体窗口组合**

| 窗口                | 建议初始逻辑尺寸   |
| ----------------- | ---------- |
| Q65 Console       | 1060 × 620 |
| Wide Graph        | 1060 × 320 |
| Astronomical Data | 340 × 480  |

三个窗口均支持独立停靠、浮动、隐藏及布局恢复。关闭 Wide Graph 和天文窗口不影响通信任务；接收、解码、天文计算不依赖窗口是否可见。

上述尺寸为设计初值，根据实际 DPI 和工作区域适配。

## **3. 通联操作逻辑**

### **3.1 核心操作控件**

| 控件        | 实现语义                  |
| --------- | --------------------- |
| Monitor   | 开始或恢复持续接收             |
| Stop      | 停止监听，并正确结束依赖接收的自动会话   |
| Enable TX | 允许在有效发射时隙发送选定消息       |
| Halt TX   | 立即取消待发任务或终止当前发射       |
| Auto Seq  | 自动根据接收消息推进标准交换        |
| Tune      | 复用现有安全 PTT 与音频链路发送调谐音 |
| Decode    | 对保留的接收周期重新尝试解码        |
| Erase     | 清空指定解码显示区域            |
| Clear Avg | 清除实际原生解码器的平均历史        |
| Log QSO   | 打开现有通联日志确认窗口          |

重点是将 **接收状态、自动序列、发射授权** 分离，而不是继续使用当前的单一 Auto QSO 按钮启动整个任务。

### **3.2 标准消息操作**

DX Call

Report (dB)

Generate Std Msgs / 生成标准消息

Tx1

Tx2

Tx3

Tx4

Tx5

Tx6

Auto Seq

Enable TXHalt TX

下一条待发消息

**HB9Q BG5JSU OL79**

模拟待机 · 仅交互原型，不控制电台

Tx1～Tx6 支持手动编辑、标准消息重新生成以及 Next TX 选择。实际编码器负责判断消息是否能够编码。

正在发送的消息与下一时隙消息分别保存。用户修改 Next TX 时，不应导致当前已提交的音频波形被意外替换。

### **3.3 自动序列状态机**

```mermaid
flowchart TD
 A[Monitor 持续监听] --> B[选择 DX 或 CQ]
 B --> C[生成标准消息]
 C --> D{Enable TX?}
 D -->|否| E[继续接收及更新待发消息]
 E --> D
 D -->|是| F[等待有效 UTC 时隙]
 F --> G[CAT 频率准备]
 G --> H[PTT 确认及音频发射]
 H --> I[释放 PTT]
 I --> J[接收对方消息]
 J --> K{QSO 已完成?}
 K -->|否| L[Auto Seq 推进或手动选择消息]
 L --> D
 K -->|是| M[停止自动发射并确认日志]
 H -. Halt TX .-> I
```

继续复用 `Ft4QsoSequence` 和 `LocalQ65AutoSession` 中已验收的标准交换语义，重构会话调度及 UI 状态绑定。

实现时需要覆盖指定呼号追台、CQ 呼叫、标准报告交换、RRR/RR73/73、有限重试、异常解码、无关电台消息、取消及奇偶时隙推迟。

### **3.4 鼠标交互**

| 操作         | WSJT-X 默认风格      |
| ---------- | ---------------- |
| 双击解码消息     | 选择目标、设置接收频率、生成消息 |
| 双击瀑布       | 设置 RX AF         |
| Shift + 双击 | 设置 TX AF         |
| Ctrl + 双击  | 同时设置 RX/TX AF    |
| 滚轮         | 频率缩放             |
| 右键         | 相关上下文菜单          |

提供 SkyRoof FT4 单击操作兼容选项。双击解码后自动启用 TX 同样作为可配置操作偏好，不写死为唯一行为。

## **4. UTC 时隙与发射调度**

T/R60 s

TX EvenTX Odd

当前周期进度

# **32 / 60 s**

下一周期倒计时

# **28 s**

时隙演示，不使用当前真实 UTC 时间。

生产实现使用绝对 UTC 时间计算时隙，而非依靠 UI Timer 累加时间。

继续保留现有发射调度链路：

`等待时隙 → CAT 准备 → PTT 确认 → 音频发射 → PTT 释放`

UI 显示真实调度状态及已确定的发射时刻。当前完整时隙解码可能导致下一发射机会被推迟，此时应显示实际安排，不采用超时强行发射。

### **当前支持的 Q65 子模式**

以已经核实的 `Q65Codec.Submodes` 为准：

| T/R 周期 | 支持子模式     |
| ------ | --------- |
| 15 s   | A         |
| 30 s   | A         |
| 60 s   | A、B、C、D、E |
| 120 s  | D、E       |
| 300 s  | A         |

UI 将周期和子模式分开选择，但只组合当前后端实际支持的模式。后续 MFSK 增加新模式时同步扩展。

## **5. Q65 解码与信号显示**

### **5.1 单周期和平均解码**

底层继续单周期与同奇偶周期 AVG，显示按 Band Activity / RX Frequency 分区，使用真实元数据标记 RX 或 AVG；同一回调内同消息且频差 ≤4 Hz 优先单周期，保留 AVG 独有结果。右侧按新到达消息的当前 RX AF ± 容差筛选并保留通联历史，TX 仅显示于右侧；Clear Avg 只清累积不清历史。

当前 `Q65Decode` 数据结构：

```
internal sealed record Q65Decode(
    string Text,
    float FrequencyHz,
    float DtSeconds,
    float SnrDb,
    byte Flags,
    byte ApType);
```

实施时核对 MFSK C ABI v3 中 `Flags`、`ApType` 及平均解码标识的具体定义，必要时完善托管映射。

要求单周期结果、平均结果、本台已发送消息、AP 类型和时隙身份均可追踪。不能因为开启 AVG 就将所有结果标记为平均解码。

### **5.2 AVG 与 AP 生命周期**

| 操作                | AVG 状态处理         |
| ----------------- | ---------------- |
| 切换界面语言            | 保留               |
| 切换主题              | 保留               |
| 隐藏 Wide Graph     | 保留               |
| 调整瀑布显示参数          | 保留               |
| Clear Avg         | 清除               |
| 切换解码子模式           | 按原生解码器要求重建       |
| 更换 DX Call / Grid | 更新 AP，核实平均数据兼容性  |
| 调整 RX AF / F Tol  | 优先原位更新；需要重建时明确处理 |
| 音频源发生不连续          | 按真实时隙与样本连续性处理    |

避免不必要的解码器重启。对于确实会使平均数据失效的配置变化，则应正确重新建立相应的平均状态。

### **5.3 瀑布性能重构**

当前存在两个值得解决的工程问题：

第一，`LocalQ65Receive.Push()` 在采样处理锁内执行 FFT。

第二，`Q65Waterfall.Push()` 通过复制整张位图并逐像素写入新行实现滚动。

目标架构：

```mermaid
flowchart TD
 A[48 kHz PCM] --> B[轻量采样分发]
 B --> C[UTC 时隙 PCM 收集]
 B --> D[频谱采样队列]
 C --> E[MFSK Q65 Decoder]
 D --> F[FFT 工作线程]
 F --> G[频谱缓存]
 G --> H[Wide Graph UI]
 E --> I[解码结果事件]
 I --> J[主窗口及 QSO 状态机]
```

频谱渲染不应阻塞 PCM 时隙收集。UI 慢速消费时允许跳过部分显示帧，但不能因此丢失用于 Q65 解码的 PCM 样本。

采用持久化 FFT 缓冲区、环形瀑布位图及批量像素写入，保留真实 UTC 时间标签。

## **6. EME 天文与多普勒功能**

### **6.1 多普勒模式**

| 模式                         | 实施要求                |
| -------------------------- | ------------------- |
| None                       | 不接管电台频率             |
| Nominal CAT                | 使用操作员设定的基准 USB Dial |
| Full Doppler to DX Grid    | 双站路径收发补偿            |
| Own Echo                   | 固定 TX 基准，补偿本台月面回波   |
| Constant Frequency on Moon | 以月面参考频率建立补偿         |
| On DX Echo                 | 按 WSJT-X 对应参考系实现    |
| Call DX                    | 按 WSJT-X 对应参考系实现    |
| RX Only                    | 提供独立接收补偿选项          |

新增兼容模式必须严格核对 WSJT-X 的频率参考定义。不能将目前 SkyRoof 的双向 Self Echo 补偿直接改名为 WSJT-X Own Echo。

### **6.2 现有 Orekit 算法复用**

现有 `EmePathPrediction` 已提供两个方向的频率比及传播时延：

```
EmePathPrediction(
    ReceiveRatio,
    TransmitRatio,
    IncomingDelaySeconds,
    OutgoingDelaySeconds
);
```

对现有双站补偿模式，继续使用：

\\[ f\_{\mathrm{RX,dial}}= (f_0+f\_{\mathrm{AF,RX}})R\_{\mathrm{RX}} -f\_{\mathrm{AF,RX}} \\]

\\[ f\_{\mathrm{TX,dial}}= \frac{f_0+f\_{\mathrm{AF,TX}}}{R\_{\mathrm{TX}}} -f\_{\mathrm{AF,TX}} \\]

其中 \\(R\_{\mathrm{RX}}\\) 和 \\(R\_{\mathrm{TX}}\\) 为对应传播方向的频率比。

新增模式应独立定义参考频率、传播方向及补偿历元。

保留变频器 LO 偏移处理、CAT 所有权、PTT 前频率准备和原有频率恢复逻辑。

### **6.3 天文状态结构化**

将当前直接返回格式化字符串的 `Q65Astronomy.Read()` 重构为结构化数据快照。

建议包含：

| 数据类别    | 字段                             |
| ------- | ------------------------------ |
| 本台月球位置  | Az、El、Range                    |
| DX 月球位置 | Az、El、Range                    |
| 路径计算    | RX/TX 光行时及频率比                  |
| 多普勒     | SelfDop、DxDop、RX/TX correction |
| CAT     | 目标频率、读回频率、状态                   |
| 数据来源    | 星历历元、EOP 质量                    |
| 可用窗口    | 双站共同月面可见时间                     |

极化预测、月面多普勒展宽、时隙内连续去啁啾不作为本次 UI 重构的强制功能。

## **7. 多语言、主题与配置持久化**

### **7.1 完整双语支持**

统一接入现有：

```
SkyRoof/Localization/
├── UiLocalizationService.cs
├── UiStrings.resx
└── UiStrings.zh-CN.resx
```

覆盖菜单、窗口标题、按钮、表头、工具提示、设置项、解码状态、天文标签、CAT 状态及用户可读错误消息。

运行时语言切换不得重启 RX、清除 AVG、中断 QSO、改变 CAT/PTT 状态或重新创建停靠窗口。

呼号、Maidenhead 网格、实际通联消息、Q65 子模式标识和协议字段保留原始格式。

### **7.2 深浅主题**

**浅色主题**

UTC　 dB　 DT　 Freq

CQ HB9Q JN47

BG5JSU HB9Q -25

HB9Q BG5JSU R-25

Monitor

Halt TX

**深色主题**

UTC　 dB　 DT　 Freq

CQ HB9Q JN47

BG5JSU HB9Q -25

HB9Q BG5JSU R-25

Monitor

Halt TX

遵循 SkyRoof 全局主题系统，保留 WSJT-X 风格紧凑操作界面，并允许用户自定义消息分类颜色。

### **7.3 配置持久化**

参考 `Ft4ConsoleSettings`，建立 `Q65ConsoleSettings`。

| 配置分组      | 保存内容                         |
| --------- | ---------------------------- |
| Receive   | RX 音频源、声卡、RX AF、F Tol        |
| Transmit  | TX 声卡、TX AF、增益、音频延迟          |
| Decoder   | T/R、Submode、AP、AVG、Max Drift |
| EME       | 多普勒模式、频率参考及显示选项              |
| Waterfall | 色板、对比度、Bins/Pixel、N Avg      |
| Messages  | 颜色、字体、消息保存                   |
| Operation | Auto Seq、鼠标交互偏好、重试次数         |
| Layout    | 停靠位置、窗口尺寸、分割比例               |

允许恢复正常操作偏好，但不在程序重新启动时自动恢复上一次未结束的发射任务或持续 PTT 状态。

## **8. QSO 日志系统**

复用 SkyRoof 现有 FT4 日志及 QSO Entry 相关实现，不建立独立且互不兼容的日志数据库。

记录内容包括呼号、网格、UTC 起止时间、收发报告、RF 频率、Q65 模式及子模式和传播方式。

EME 通联的 ADIF 字段需要核对实际标准定义，例如 `PROP_MODE=EME`。

自动序列完成后弹出日志确认窗口，支持 Save、Edit 或取消记录。手动完成的 QSO 同样可以通过 Log QSO 写入日志。

## **9. 软件架构**

```mermaid
flowchart TD
 A[Q65 Console] --> S[Q65 Console Session]
 B[Wide Graph] --> S
 C[Astronomical Data] --> S
 S --> D[Q65 Console State]
 S --> E[LocalQ65Receive]
 S --> F[LocalQ65Transmit]
 S --> G[LocalQ65AutoSession]
 S --> H[Q65 Doppler Controller]
 S --> I[QSO Logging Adapter]
 E --> J[MFSK Q65 Decoder]
 E --> K[AF Spectrum Worker]
 F --> L[MFSK Encoder / WASAPI]
 G --> M[Ft4QsoSequence]
 H --> N[Orekit EME Path]
 H --> O[CAT Control Engine]
 I --> P[SkyRoof QSO Entry / Log]
```

核心思想是三个 UI 窗口共享同一个 Q65 会话，不允许三个窗口分别维护相互冲突的接收器、CAT 连接或发射状态。

### **建议代码组织**

```
SkyRoof/
├── Panels/
│   ├── Q65ConsolePanel.cs
│   ├── Q65ConsolePanel.Layout.cs
│   ├── Q65ConsolePanel.Localization.cs
│   ├── Q65ConsolePanel.Interaction.cs
│   ├── Q65WideGraphPanel.cs
│   └── Q65AstronomicalDataPanel.cs
├── Q65/
│   ├── Q65ConsoleSession.cs
│   ├── Q65ConsoleState.cs
│   ├── Q65DopplerController.cs
│   ├── Q65Astronomy.cs
│   ├── Q65AfSpectrum.cs
│   ├── LocalQ65Receive.cs
│   ├── LocalQ65Transmit.cs
│   └── LocalQ65AutoSession.cs
├── Widgets/
│   ├── Q65MessageListWidget.cs
│   ├── Q65WaterfallWidget.cs
│   └── Q65TimeBar.cs
├── Settings/
│   └── Q65ConsoleSettings.cs
└── Localization/
    ├── UiStrings.resx
    └── UiStrings.zh-CN.resx
```

这是初步模块划分。现有 FT4 控件能够合理复用时，优先抽取公共组件，不强制按照目录重复创建功能。

## **10. 完整开发任务清单**

以下清单作为后续实施及验收台账。P0～P2 属于整体计划范围，不表示当前已经完成。

### **实施验收台账**

初始状态：0 / 24（实时状态见验收台账）

**P0 — 基础架构与 UI**

0/9

P0.1　重构 Q65 Console Session 与强类型状态

P0.2　实现 WSJT-X 风格双解码区主窗口

P0.3　独立 Wide Graph DockContent

P0.4　独立 Astronomical Data DockContent

P0.5　Monitor / Enable TX / Auto Seq 分离

P0.6　Tx1～Tx6 标准消息及手动编辑

P0.7　UTC 时隙进度及发射状态

P0.8　中英文资源、运行时语言切换

P0.9　主题、DPI、设置及布局持久化

**P1 — 专业操作与性能**

0/8

P1.1　Single-Period / Average 真实结果分类

P1.2　Clear Avg、AP、重复解码生命周期

P1.3　Wide Graph 频率标尺、缩放及显示参数

P1.4　RX/TX 标记及 FT4 / WSJT-X 鼠标交互

P1.5　FFT 工作线程与持久化瀑布缓存

P1.6　音频电平、解码状态与诊断

P1.7　QSO Entry / 日志 / ADIF 联动

P1.8　参数原位更新及下一时隙生效机制

**P2 — 高级 EME 功能与收敛**

0/7

P2.1　结构化 Orekit 天文数据

P2.2　Full Doppler / Own Echo 数学及 CAT 验收

P2.3　CFOM / On DX Echo / Call DX / RX Only

P2.4　双站共同月面窗口与实际频率读回

P2.5　Q65 Sync 原生接口可行性及实现

P2.6　共享 Desktop / Station 会话模型评估

P2.7　完整回归、aislop 与集成发布验收



P2.5 取决于原生后端能否提供真实同步数据；若需要扩展 MFSK ABI，应先完成独立兼容性分析，不以虚构同步曲线替代。P2.6 是共享架构评估，不要求本轮强制重构整个远程工作台。

## **11. 测试与验收体系**

### **11.1 功能与 UI 验收**

| 测试编号  | 测试内容           | 通过标准            |
| ----- | -------------- | --------------- |
| UI-01 | 三窗口打开、关闭、浮动、停靠 | 会话状态一致          |
| UI-02 | 100～200% DPI   | 关键控件无裁剪         |
| UI-03 | 中文 / 英文切换      | 不重建通信会话         |
| UI-04 | 深浅主题切换         | 文本及状态清晰可辨       |
| UI-05 | 瀑布点击及缩放        | RX/TX 频率映射正确    |
| UI-06 | 解码消息选择         | 呼号、网格、频率和消息正确关联 |
| UI-07 | 程序重启           | 设置及布局正确恢复       |
| UI-08 | 隐藏辅助窗口         | 不影响解码与发射任务      |

### **11.2 数字通信验收**

| 测试编号   | 测试内容                     |
| ------ | ------------------------ |
| DSP-01 | 所有现有 Q65 子模式编码与解码        |
| DSP-02 | V2.0.4 与新版本相同 PCM 解码结果对照 |
| DSP-03 | AVG 累积、清除与连续时隙           |
| DSP-04 | AP 参数修改及实际类型标记           |
| DSP-05 | 单周期与平均结果分类               |
| DSP-06 | 参数变化时接收器生命周期             |
| DSP-07 | FFT 队列、UI 慢速消费与 PCM 完整性  |
| DSP-08 | 15～300 秒模式时隙处理及内存稳定性     |

### **11.3 CAT、EME 与发射验收**

| 测试编号   | 测试内容                  |
| ------ | --------------------- |
| TX-01  | 所有支持周期的奇偶时隙           |
| TX-02  | CAT 频率准备先于 PTT        |
| TX-03  | 延迟应答及错过时隙后的正确推迟       |
| TX-04  | Halt TX 和取消恢复         |
| TX-05  | 发射完成后的 PTT 释放         |
| TX-06  | 与 FT4 等其他音频发射路径的所有权协调 |
| EME-01 | 双站光行时及多普勒数值回归         |
| EME-02 | 各新增模式的参考系、方向和符号       |
| EME-03 | 144、432、1296 MHz 频率计算 |
| EME-04 | 变频器 LO 偏移及 CAT 实际读回   |
| EME-05 | 共同月面窗口及无星历时的状态反馈      |

### **11.4 自动 QSO 与日志**

涵盖 CQ、指定呼号追台、无关电台消息、报告交换、AP 更新、有限重试、异常退出、奇偶时隙推迟、手动消息覆盖及日志保存。

### **11.5 性能评估**

| 指标       | 验收原则            |
| -------- | --------------- |
| PCM 连续性  | 测试输入无新增样本丢失     |
| FFT 处理   | 与采样处理锁分离        |
| UI 刷新    | 不阻塞解码工作线程       |
| 瀑布内存     | 有界历史缓存          |
| 解码耗时     | 与 V2.0.4 基线比较   |
| CPU / 内存 | 记录空闲、接收、解码及发射状态 |
| Orekit   | 避免重复构造及无效高频计算   |
| CAT 更新   | 按真实通信需求及协议能力执行  |

性能测试以实际测量数据为依据，不设置缺少工程依据的硬性 CPU 占用率或刷新率门槛。

## **12. 实施顺序与发布流程**

**阶段 A — 建立开发基线**

从 V2.0.4 对应已验证源码建立开发分支，保存本计划、基线测试结果及模块关系。

**阶段 B — P0 实施**

完成会话架构、三个窗口、主要操作流程、双语与配置系统。

**阶段 C — P1 实施**

完成解码分类、频谱优化、操作联动、平均状态与日志。

**阶段 D — P2 实施**

完成 EME 多普勒模式扩展、天文数据及高级功能收敛。

**阶段 E — 完整测试**

全局接口调用核查、Windows 编译、DSP 回归、CAT/PTT、集成测试和 aislop。

**阶段 F — V2.0.5 发布**

用户界面验收、PR 合并、发布元数据更新、正式 master 构建及安装包 SHA-256 校验。

考虑到 V2.0.4 曾连续出现构造函数参数遗漏和测试调用接口未同步的问题，本轮必须在完整 CI 前主动进行全仓库相关接口调用核查，包括生产代码、测试项目、共享源文件、原生 ABI 及构建配置。

尽量在 P0～P2 完成收敛后统一启动完整集成 CI，实施期间可以执行针对性的低成本编译与单元测试，不必等待每一次完整打包结果才发现简单错误。

## **13. 最终交付标准**

## **SkyRoof Plus V2.0.5**

Q65 Console V2 · WSJT-X Style · EME Workspace

WSJT-X 风格 Q65 主工作台

独立 Wide Graph

独立 Astronomical Data

完整中英文与深浅主题

自动与手动 QSO 操作

Orekit 双站月面多普勒

高性能频谱及瀑布显示

现有 CAT、MFSK、日志系统集成

完整 Windows 构建和质量门禁

设计已冻结；实施进度以独立验收台账为准。

建议将完整计划保存至：

`docs/architecture/q65-console-v2.zh-CN.md`

并使用：

`docs/quality/q65-console-v2-acceptance.md`

记录后续测试、实际性能、已完成任务和验收边界。

**这份计划作为后续 Q65 V2 开发的统一设计基准，替代前两版分散方案。** UI 布局已经按照你认可的 WSJT-X 风格定型，不再重新探索卡片式工作台。后续重点转向代码实现、功能完整性和工程验收。

实施状态以验收台账和实际提交为准。新增多普勒模式及原生同步曲线仍需要技术验证，真实 RF、EME 通联和音频硬件表现则不能由 CI 结果直接代替。
