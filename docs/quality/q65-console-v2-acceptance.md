# Q65 Console V2 — 实施及验收台账

- 目标：V2.0.5；分支 `feature/q65-console-v2`。
- 基线：`ec7731c3c852d3885c2ce351fe90d2e8451d9144`（master，V2.0.4 发布请求 attempt 2）。
- 设计：[完整计划](../architecture/q65-console-v2.zh-CN.md)。
- 基线发布说明记录 PR #266 候选 f8fdeb7：16/16 workflows、2301/2301 Windows tests、6/6 benchmarks；本台账未独立复跑，不视为本轮结果。
- 原则：待实施 → 实施中 → 待验收 → 通过；阻塞/延期需写明理由。每项通过必须关联提交、命令/测试报告或人工验收记录。
- 初始计数：0/24 通过；P0 0/9、P1 0/8、P2 0/7。

## 1. 实施项目

| 编号 | 内容 | 状态 | 证据 |
|---|---|---|---|
| P0.1 | 重构 Q65 Console Session 与强类型状态 | 待验收 | 独立会话持有 RX、TX 生命周期与频谱快照；共享三窗口，待测试 |
| P0.2 | 实现 WSJT-X 风格双解码区主窗口 | 待验收 | WSJT-X 风格双解码区及菜单、日志入口、消息操作已接入 |
| P0.3 | 独立 Wide Graph DockContent | 待验收 | 独立 DockContent 与频率缩放、色板、Flatten、对比度、累计显示 |
| P0.4 | 独立 Astronomical Data DockContent | 待验收 | 独立 DockContent、Orekit 强类型快照、双站窗口及 CAT 读回 |
| P0.5 | Monitor / Enable TX / Auto Seq 分离 | 待验收 | 监听、独立 Enable/Halt TX、Auto Seq 和手动接管已接入；运行时切换回 Auto Seq 仍待完善 |
| P0.6 | Tx1～Tx6 标准消息及手动编辑 | 待验收 | 六条消息及手动编辑、自动序列已接入；自动生成覆盖编辑文本行为待核对 |
| P0.7 | UTC 时隙进度及发射状态 | 待验收 | UTC 进度、Armed 实际发射目标时刻、当前活动消息 |
| P0.8 | 中英文资源、运行时语言切换 | 待验收 | 中英文 UI 资源及运行中切换已接入；部分动态诊断仍为英文 |
| P0.9 | 主题、DPI、设置及布局持久化 | 待验收 | 配置、停靠恢复、DPI 初始适配、主题及消息颜色已接入；实际窗口测试待做 |
| P1.1 | Single-Period / Average 真实结果分类 | 待验收 | 独立单期路径、奇偶 AVG 句柄、首次单期不标 AVG；真实 AP subtype 受原生接口限制 |
| P1.2 | Clear Avg、AP、重复解码生命周期 | 待验收 | Clear Avg、独立手动重新解码、AP 参数与原生设置更新；实际 AP subtype 受限 |
| P1.3 | Wide Graph 频率标尺、缩放及显示参数 | 待验收 | 真实 FFT bin 标尺、Bins/Pixel、Start、色板、Flatten、Spec%、当前/累计独立显示已接入；验证待完成 |
| P1.4 | RX/TX 标记及 FT4 / WSJT-X 鼠标交互 | 待验收 | RX/TX/容差/带宽标记、鼠标交互、消息与 UTC 瀑布区间关联 |
| P1.5 | FFT 工作线程与持久化瀑布缓存 | 待验收 | FFT worker + 池化采样缓冲、持久化 FFT scratch、环形 bitmap 与批量像素写入；待性能对照 |
| P1.6 | 音频电平、解码状态与诊断 | 待验收 | RMS dBFS、解码状态、PCM 捕获/丢弃、FFT 丢帧和样本间断计数 |
| P1.7 | QSO Entry / 日志 / ADIF 联动 | 待验收 | 已接入既有确认/编辑窗口与 managed ADIF；外部 logger DLL Q65 元数据兼容性未验证 |
| P1.8 | 参数原位更新及下一时隙生效机制 | 待验收 | 配置快照与 native set_params/set_extras 在完整时隙之间调用；子模式改变重建 RX；行为待验证 |
| P2.1 | 结构化 Orekit 天文数据 | 待验收 | OrbitObservation 与 EmePathPrediction 强类型快照，实际光行时和数据质量已接入 |
| P2.2 | Full Doppler / Own Echo 数学及 CAT 验收 | 待验收 | 双站 Full / Own Echo 模式按各自参考频率，保留 CAT/PTT 链路；数学单测已新增 |
| P2.3 | CFOM / On DX Echo / Call DX / RX Only | 待验收 | CFOM 精确单程光行时比、On DX Echo 远端自身回波、Call DX 固定观察频率、RX Only 已接入；待独立数值验收 |
| P2.4 | 双站共同月面窗口与实际频率读回 | 待验收 | 48h 双站几何共同窗口与真实 CAT 请求/读回字段已接入；EOP 数据质量来自 OrbitObservation；待验收 |
| P2.5 | Q65 Sync 原生接口可行性及实现 | 条件不满足 | 固定 MFSK 8ce588d 的 Q65 RowDetail 未填充 sync_score/cv，也没有同步扫描曲线；不伪造；待上游真实接口 |
| P2.6 | 共享 Desktop / Station 会话模型评估 | 待验收 | 继续复用 Ft4QsoSequence、Q65SlotTiming 与 Q65 编解码契约；Station 保留远程授权及 signal-ring 生命周期，Desktop 保留本地音频/CAT owner，不强制合并传输层 |
| P2.7 | 完整回归、aislop 与集成发布验收 | 实施中 | 主线候选进入 CI；无测试结果前不得标通过 |

## 2. 可追踪测试用例

| 编号 | 用例 / 通过标准 | 状态 | 证据 |
|---|---|---|---|
| UI-01 | 三窗口打开、关闭、浮动、停靠；会话状态一致 | 待测 | — |
| UI-02 | 100～200% DPI；关键控件无裁剪 | 待测 | — |
| UI-03 | 中文 / 英文切换；不重建通信会话 | 待测 | — |
| UI-04 | 深浅主题切换；文本及状态清晰可辨 | 待测 | — |
| UI-05 | 瀑布点击及缩放；RX/TX 频率映射正确 | 待测 | — |
| UI-06 | 解码消息选择；呼号、网格、频率和消息正确关联 | 待测 | — |
| UI-07 | 程序重启；设置及布局正确恢复 | 待测 | — |
| UI-08 | 隐藏辅助窗口；不影响解码与发射任务 | 待测 | — |
| DSP-01 | 所有现有 Q65 子模式编码与解码 | 待测 | — |
| DSP-02 | V2.0.4 与新版本相同 PCM 解码结果对照 | 待测 | — |
| DSP-03 | AVG 累积、清除与连续时隙 | 待测 | — |
| DSP-04 | AP 参数修改及实际类型标记 | 部分受限，待测 | AP 参数已接入；当前 MFSK Q65 RowDetail 不传播真实 AP subtype，不能证明实际类型 |
| DSP-05 | 单周期与平均结果分类 | 待测 | — |
| DSP-06 | 参数变化时接收器生命周期 | 待测 | — |
| DSP-07 | FFT 队列、UI 慢速消费与 PCM 完整性 | 待测 | — |
| DSP-08 | 15～300 秒模式时隙处理及内存稳定性 | 待测 | — |
| TX-01 | 所有支持周期的奇偶时隙 | 待测 | — |
| TX-02 | CAT 频率准备先于 PTT | 待测 | — |
| TX-03 | 延迟应答及错过时隙后的正确推迟 | 待测 | — |
| TX-04 | Halt TX 和取消恢复 | 待测 | — |
| TX-05 | 发射完成后的 PTT 释放 | 待测 | — |
| TX-06 | 与 FT4 等其他音频发射路径的所有权协调 | 待测 | — |
| EME-01 | 双站光行时及多普勒数值回归 | 待测 | — |
| EME-02 | 各新增模式的参考系、方向和符号 | 待测 | — |
| EME-03 | 144、432、1296 MHz 频率计算 | 待测 | — |
| EME-04 | 变频器 LO 偏移及 CAT 实际读回 | 待测 | — |
| EME-05 | 共同月面窗口及无星历时的状态反馈 | 待测 | — |
| QSO-01 | CQ 与指定呼号追台、标准报告及 RRR/RR73/73 | 待测 | — |
| QSO-02 | 无关电台、异常消息、AP 更新、有限重试、取消及奇偶推迟 | 待测 | — |
| QSO-03 | 手动覆盖 Next TX 不改变已提交波形；日志确认/编辑/取消、ADIF | 待测 | — |
| PERF-01 | PCM 连续性、FFT 锁分离、慢 UI 不阻塞、缓存有界 | 待测 | — |
| PERF-02 | 对照 V2.0.4 解码耗时、记录 RX/TX/空闲 CPU 与内存 | 待测 | — |
| PERF-03 | Orekit 计算复用、CAT 更新符合实际协议需求 | 待测 | — |
| INT-01 | 全仓接口调用、共享源、MFSK ABI、构建配置一致性 | 待测 | — |
| INT-02 | Windows 构建、单元/集成回归、aislop | 待测 | — |
| REL-01 | 用户 UI 验收、PR 合并、正式 master 构建、资产 SHA-256 | 待测 | — |
| FIELD-01 | RF、真实 EME QSO、WASAPI 实际硬件表现 | 待实机 | 不由 CI 替代 |

## 3. 关键约束

- P2.5 仅在原生后端可提供真实同步数据时实现；ABI 扩展需兼容性分析，禁止伪造曲线。
- P2.6 评估共享 Desktop/Station 架构，不强制重构远程工作台。
- 不修改已认可的离线遥测 UI；保留现有 FT4/CAT/PTT/发布门禁，不无依据新增限制。
- P0–P2 收敛后统一完整 CI；实施中可运行针对性编译和单测。
- 性能以实测与基线对照为依据，不凭空规定 CPU 或帧率阈值。

## 4. 初始模块扫描

| 模块 | 已核对现状 |
|---|---|
| Q65ConsolePanel.cs | 单窗口持有 RX、TX、FFT 缓存、天文计时器、控件；Monitor/Auto QSO 尚未分离。 |
| LocalQ65Receive.cs | UTC PCM 时隙及解码 worker 已存在；FFT 在采样锁内执行。 |
| LocalQ65Transmit.cs | 原生编码、CAT 准备、硬件 PTT 确认、定时音频与释放链路可复用。 |
| LocalQ65AutoSession.cs | 复用 Ft4QsoSequence，按完整相反奇偶 RX 窗口推进。 |
| Q65Astronomy.cs | 已有双站路径计算与 USB dial/AF 公式，Read 返回格式化文本。 |

## 5. 验收记录

2026-12-10：创建分支、固化计划与台账；本轮尚未执行新版本构建、单元测试或实机验收。

2026-12-10：P0.1 首批生产代码迁移：Q65ConsoleSession 持有 RX 输入、接收器、频谱快照及 TX 生命周期；主窗口改为委托调用。新增两项生命周期回归用例（未执行）。尚未完成 Monitor/Enable TX/Auto Seq 分离或三窗口共享。现有 PTT/CAT 及编码器不变。

2026-12-10：WSJT-X 布局、独立 Wide Graph/Astronomical Data、停靠恢复、Tx1–Tx6、UTC 进度、初始双语及 Q65 配置已接入；未触发 CI，仍需完整后端与验收。

2026-12-10：核对固定 MFSK 8ce588d 的 mfsk.h 与 decoder/q65.rs：AVG 进入 MultiPeriod::step，非 AVG 进入 DecodeRequest；Flags 位 0/1 为哈希与复制 TX，位 2/3 为有效 sync_score/cv，不存在平均标记。桌面独立运行两个句柄并按调用路径分类；参数在解码 worker 内更新，手动重解码隔离，新增独立 FFT 队列。原生 Q65 RowDetail 未记录 AP method；未宣称 AP 类型已闭合。未执行测试。

2026-12-10：Wide Graph 采用 UTC 样本终点时间、256 帧环形历史、LockBits 行写入、频率映射、当前/累计频谱、显示平均及修饰键。FFT 计算及显示帧丢弃与 PCM 时隙独立。没有将原生 Q65 同步标量伪装成扫描曲线；待运行性能与 UI 验收。

2026-12-10：对照 WSJT-X 官方 2.7.0 用户指南 https://wsjt.sourceforge.io/wsjtx-doc/wsjtx-main-2.7.0.html 与 astro.cpp https://sources.debian.org/src/wsjtx/2.7.0%2Brepack-1/widgets/astro.cpp/，采用方向相关频率比而非简单加减 Hz；新增单程比、对端自身回波到达历元、八种模式及共同窗口。Call DX 捕获可用 CAT RX 读回或操作员基准频率；接收/发射 RF 均保留 LO 偏移及 PTT 前准备。测试待运行，EOP 独立数据文件历元未由现有接口公开，不编造。

2026-12-10：Enable TX 手动授权持续相同奇偶时隙、Auto Seq 手动接管、已提交波形快照、Halt TX、15 秒 Tune 复用 PTT 确认和释放路径；加入 TX 行、调度 UTC 及 QSO 确认窗口。Q65 使用现有 managed ADIF logger（旧外部 DLL 未验证字段兼容性）；MFSK/Q65、频率、EME、起止时间及 APP_SKYROOF_Q65_SUBMODE；不向 FT4 UDP 或 AMSAT 上报。修复 RX 结果提前读取消耗后续时隙及旧声卡回调跨会话问题。均未执行构建/测试。

2026-12-10：补齐保存/工具/帮助、上下文菜单、波段与倒计时、消息色彩/字号/存档、选择后自动发射偏好、频谱对比度，原生同步标量以 tooltip 展示；EME 日志传播方式由显式偏好决定而非 EME delay 自动推断。ADIF 规范 https://www.adif.org/318/ADIF_318.htm （MFSK/Q65、PROP_MODE=EME）。增加 ADIF、波段、Tune、手动接管、FFT 和 zoom 回归测试。尚未运行 CI。

2026-12-10：AVG 分离奇偶时隙的原生句柄，使用连续同奇偶索引；首次单期结果不标 AVG。PCM 过载、FFT 丢帧和样本时间不连续计数显示；消息选择按实际 UTC 区间关联瀑布历史。自动序列发射请求检查对应 RX worker 仍有效。按用户授权，不设中途人工审核，主线候选统一进入现有 CI/aislop；原生 AP subtype / Q65 Sync 受限，实际硬件与性能对照仍待验收，未标通过。

### 首轮集成候选

- 不设置中间人工批准点；使用现有 Windows、集成与 aislop 工作流，不降低门禁。
- P2.5 是条件项目：固定原生 Q65 实现未提供真实 sync 曲线或有效逐行同步标量；AP subtype 也没有可靠来源。源码：[decoder/q65.rs](https://github.com/Iu-yang1/mfsk-core-tx5dr/blob/8ce588da3c77178eb0e599236870852bccd5fe6b/mfsk-core/src/decoder/q65.rs)、[mfsk.h](https://github.com/Iu-yang1/mfsk-core-tx5dr/blob/8ce588da3c77178eb0e599236870852bccd5fe6b/mfsk-ffi/include/mfsk.h)。
- 当前聊天环境无 Windows/.NET 编译工具；本轮尚无实际构建、单元测试、UI 实测或性能数据。不宣称 24 项通过。
- 运行时重新启用 Auto Seq、自动生成对手动编辑的处理、动态状态本地化仍需后续收敛；此候选用于暴露集成问题，不作为发布版。

2026-12-10：首轮 HEAD 41ceee8 的 10 个 PR workflow 中 9 个成功；Windows 2315/2315 tests、6/6 benchmarks；aislop 21 个新增告警，未改基线。第二轮拆分布局/TX/参数对象，移除新增空值断言与宽泛吞错；Auto Seq 可在保留授权后重新开始标准交换，使用未提交时隙下限，手动编辑的模板保留，显式 Generate 恢复默认。增加下一时隙恢复用例。新候选待 CI，旧测试结果不转移。

2026-12-10：从原固定 MFSK 8ce588da3c77178eb0e599236870852bccd5fe6b 派生专用分支 feature/skyroof-q65-ap-provenance，固定到 41d6bcbfce417345d507aaef74010bdf73746b26；原生 Q65Result.ap 通过现有 ABI v3 method 返回 BP/AP，真实 AP 编号无来源保持缺失；新增 Rust RowDetail 测试与 managed blind roundtrip 断言，统一 3 个构建工作流固定 SHA 和对应源码许可证引用。原生同步扫描曲线依然没有现成 ABI，P2.5 条件不满足，保留待后续独立设计。接收/自动序列/发射状态使用资源键和值而非固定英文，切换语言重绘状态不重启会话。实际设备与独立数值/性能验收尚未执行。

2026-12-10：第二轮 e0cee92 的 aislop 已通过（run 48483286359）；新增 AP/本地化候选及运行中 Auto Seq 接管中断 RX wait 而不取消已提交音频、窗口直接 Dispose 生命周期、真实 Q65 WinForms 中英文及 100/125/150/200% 缩放测试和截图（Windows runner，非实机 DPI）。新提交仍需全量 CI 验证，不能引用前次结果替代。

2026-12-10：HEAD 86f6308 Compile Check 48484175680：2320/2320 Windows tests、6/6 benchmarks；native Q65 ABI 48484175724、aislop 48484175670、DSP 集成、Host/Station E2E、离线回放及遥测 IQ/RF、Docs 均通过。集成打包当时仍运行。修复 Clear Avg/config epoch 与在途平均结果、手动重解码不更新实时 QSO 报告、旧 RX worker 的频谱回调、Wide Graph 按自己的 250 ms 时钟消费有界历史、UTC 样本终点时隙标签；复用当前 Orekit backend 的 Moon track。新增同奇偶连续性和 epoch 状态测试、全部五种时隙长度测试、所有十种子模式的原生往返与计时（待新 CI）。旧 HEAD 结果不替代新候选验收。

2026-12-10：MFSK main 278b29f 的 Git tree 与已验收 41d6bcb 完全一致，统一三处固定 SHA 和许可来源；新增同 runner 双 native build、5 种周期同 PCM SHA256 与文本/AF/DT/SNR 等价检查及中位耗时、CPU、managed allocations、working set JSON；此为原生对照而非整机 CPU/RAM 实测。Orekit smoke 新增 DE430 双站/自身 4 历元有限差分、144/432/1296 MHz 误差输出和共同窗口边界检查，并在本 PR 触发。待 CI；不宣称实机 CAT/RF 或 UI 人工视觉验收已通过。

2026-12-10：解码行选择修正为发信方而非第三方被呼叫方；CQ DX、向本台发来的网格/报告、相反 TX parity 和无效占位符均新增测试。显式选中实际报告时 Q65 状态机可从对应标准交换起步，不把 RRR/RR73 推断成已发送报告。实际桌面 LocalQ65Receive 48 kHz native PCM 测试模拟慢频谱消费者，要求完整 slot 解码、PCM 丢弃为零；另测 Clear Avg 过滤在途旧结果。待新 CI。

2026-12-10：HEAD 1b9eeeb Windows Compile Check 48488280894 与 Integrated Package 48488280882 desktop-client 同一失败（2333/2334）：RR73 符合 Maidenhead 四字符正则，错误推进 Grid→Report。修复共享序列的保留确认词优先级、PeerGrid 写入及 Q65 解码选择/报告解析（73 不能作为 SNR 报告），保留原失败断言并新增 FT4/FT8/MSK144/Q65 跨模式回归。Native Q65 ABI、Orekit、Foundation Simulation、aislop 在原 HEAD 均通过；新提交待 CI。

2026-12-10：HEAD fdc06c4 的 11/12 工作流通过，Windows 2342/2342 tests（Compile Check / Integrated Package）；Host Station Device E2E 首次 SGP.NET 对照路径在 ReplayChecks.cs:50 返回 Interrupted（DSP Status NotFound，Station 未读到终态）。源码发现原 Persist 使用覆盖式 File.Move，ExecuteAsync 即使持久化抛错也会注销任务；Windows 读句柄可能阻碍替换，原日志未捕获底层 I/O 异常，故不能断定该异常实际发生。候选修复改用独立不可变终态文件，旧状态兼容读取；新增初始状态文件拒绝删除共享下的取消/完成/历史测试，并更新 2.0.5 发布版本和说明。新 HEAD 全量 CI 待验收，不降低任何既有断言。旧版回滚不能保证识别新格式终态。

2026-12-10：用户实测 Q65 主窗口双解码区高度未随浮动窗口扩展，底部出现大面积空白。UI hotfix 将操作台/状态栏改为独立有界行，剩余高度全部分配解码区；设置页收纳声卡、增益、延迟、容差、漂移和重试，保留同一控件实例及 RX/TX/自动序列处理，精简主要操作按钮，解码操作仍在菜单和上下文菜单。新增实际根布局的 STA 高度分配回归，待 Windows CI 与人工视觉验收；不替换已经发布的 V2.0.5。

2026-12-10：用户确认不再使用单周期/平均独立解码表，改用 Band Activity 与 RX Frequency。保留原生双解码路径与真实来源标记；同回调同消息 ≤4 Hz 优先单周期，AVG 独有消息保留；RX 频率窗按当前 AF ± 容差筛选新消息，TX 仅在右侧；日志不重复镜像，Clear Avg 不删除历史。自动序列及 DSP 数据不变。新增单一针对性显示选择测试，Windows CI 待验收。
