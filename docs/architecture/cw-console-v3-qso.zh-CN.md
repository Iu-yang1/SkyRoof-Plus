# CW Console V3 QSO 工作流 P0–P2

固定 QSO 上下文条：CALL、RST TX/RX、QSO STEP、Prepare、Log、New QSO。下方左侧 RX 全文/时间线，右侧发送草稿、实际 TX 状态、WPM 与 2×4 宏。布局不重新排序，沿用整体缩放。Use Call 只填 CALL；不自动发射/调谐。默认 S&P Call，可选 CQ。Prepare 仅生成消息，操作者通过 Send/Ctrl+Enter 明确提交；成功交付键控器后才更新建议步骤，步骤可人工选择/重发。ACK 不是 RF 完成，不自动记日志。宏模板最多128字符，展开仍严格30字符；缺变量/无效字符/超长不截断。历史文字与实际已确认 TX 提交事件分开，绝不声称实际逐字符RF确认。日志复用原QsoEntryPanel，明确复核后由用户原Log动作保存，原有ADIF/Logger接口不重复实现。

Tune RX 首轮只支持已知正频轴的原生 SDR CW Slicer（600Hz pitch，350–850Hz通带），新鲜已确认非歧义信号，经主频控RIT路径而非第二套CAT；不写TX基准。原生外部AF/CW-R、RS-BA1、未对齐AFC软件频移不能直接反演RF，暂不启用这类调谐。原生SDR仍需实机验证采样时延/多普勒和调谐反馈；仅报告请求，不冒充硬件确认。

P0 Desktop 呼号/RST/变量宏；P1 显式辅助ESM、活动时间线、现有QSO日志复核；P2 原生SDR Tune RX和Web交互对齐。Web 独立身份、权限及设备链路不变；缺少等价的CW QSO日志与AF/RF坐标接口时明确显示边界。先通过代码审查、Windows、Web/IPC和集成构建，再合并。实机未验收。

Web：Digital 面板中统一 CW QSO 上下文、选台/已确认呼号、显式Prepare/Send、宏模板、2×4宏键、WPM编辑与回读、STOP请求与回读确认、活动时间线；Web已存在的HTTP发射为长请求，取消请求只是STOP意图，需新鲜IDLE/TX=0读回确认。当前不虚构服务端CW日志写入或AF/RF映射接口，Web只提供待复核草稿，未写日志。Desktop日志复核保存首次键控接受时的卫星/波段/UTC，而不是用后来切换的卫星覆盖；Tune RX检查观测前的模型锚点并只进行RIT请求。原生SDR调谐仍需实机证明。

验收增补：原生 CW pitch 双向频差、同坐标历史锚点变化、NaN、陈旧观测的纯逻辑回归；Web实际 Node 测试与 Desktop模板向量一致，检查展开长度及显式ESM。已查明StationDeviceService.SendCw正常返回watchdog-elapsed，interrupted不得推进建议步骤；正常返回只代表键控生命周期结果而非逐字符RF确认。Web速度读回保留请求期间的新编辑。未修改任何后端发射接口与租约。


## 第二轮：Web CW 日志闭环

- 复用现有 `POST /api/v1/station/logbook/save`，沿用 Operator/Administrator 授权和 Station SQLite；不增加数据库或写入接口。
- Log… 创建独立复核快照，保留呼号、报告和首次收到 watchdog-elapsed 的发送请求 UTC（不是射频完成时间）；没有发送记录时采用打开复核的 UTC，可编辑。切换 RX 或 New QSO 不修改已打开的复核草稿。
- 卫星、发射波段、网格需复核；USE CURRENT CAT 仅填写当前读回频率，不能假设是历史发送频率。卫星名非空时写 PROP_MODE=SAT，RST 5NN 归一化 599。空频率沿用 Station 的 0 未指定约定。
- 首次保存后固定 ID 和内容，响应不明时重试同一请求；服务器回传相同 ID 才提示已保存。关闭未确认草稿明确提示可能已经保存。成功后 New QSO 才开启下一条记录。页面卸载后的草稿持久化尚未实现。
- ESM 与首次发送时间绑定通联身份修订号，避免旧请求在呼号改回原值后推进新上下文；记录取消或失败结果。仍以现有 watchdog-elapsed 为远端结果，不声称 RF 确认。
- 新增纯逻辑 DTO、RST、UTC（包括浏览器省略 :00）、异常输入测试。需执行 Web 构建、aislop、浏览器及 Station 端到端回归；未进行硬件测试。
- 外部 AF、CW-R、Web Tune RX 与软件 AFC 样本坐标仍未闭环，不从实数音频频率猜测 RF 符号，也不新建 CAT 写入路径。

### 补充回归与原生 Tune RX 生命周期

- Native SDR Tune RX 的模型锚点随 CW worker timeline generation 变化立即失效；点击时重新核对 worker 当前 generation，避免源切换后复用旧轨迹。
- 浏览器 Playwright 增加独立日志复核、首次保存响应丢失、New QSO 不覆盖复核、原 ID/原内容重试、不调用 CW send 的交互回归。该浏览器用例模拟 HTTP 响应，不代替 Station 真正落库测试。

## 第三轮：统一坐标、Web Tune RX 与日志恢复

- Native SDR 记录实际混频器 RF 历史；外部 AF 使用 CW Pitch / CW-R、Normal Side、实测音频延迟以及历史 CAT 读回。调谐量为同历元信号 RF 与多普勒模型的差值，转入 RIT 后重置旧 RX AFC 残差。
- Web Tune RX 使用 CAT 读回时间戳与 DSP 轨迹 UTC 对齐，卫星任务通过原有 TrackingJobTune 事务提交观测及预期 RadioLink；地面路径走原有 CAT 频控。新增字段向后兼容。硬件不支持 Pitch 读回时可手工确认 Pitch。Normal Side 和 AF 延迟须实际确认。
- 键控成功回执携带服务端接受 UTC 及键控前实际 TX 频率（未读到时为 0），首次 QSO 事务保存快照。Web 自动从 TX Hz 推导波段；若同历元 tracking 快照匹配则保留 NORAD 和 RX 读回供复核，目录名称仍需确认 ADIF 名称。未获取的字段留空。
- Web 独立日志复核草稿按台站/账号/浏览器标签页保存在 sessionStorage；保存前冻结 ID 和 payload，刷新后仍可重试，不自动发射或保存。窄面板切换单列布局。
- 实机 AF 延迟、CW/CW-R、SDR 调谐中心及 Windows 实际布局尚待验证。此前集成包 Media 定时发射失败独立于 CW 日志；不放宽生产 PCM 截止时序。

新增设置的中文帮助、Web Tune RX 轨迹等待函数拆分及浏览器跨刷新同 ID 重试回归纳入原有质量门禁。没有修改 aislop 基线或测试通过条件。

## 合并前收敛：校准标签、Pitch 协议与定时 PCM

- 补齐外部 CW Normal Side / AF delay 的中文显示名及帮助，保留原完整双语覆盖测试。
- 将 CW Pitch CI-V 编解码移入独立 partial，保持原有读回逻辑；新增 300/600/900 Hz、错误 BCD、错误命令、截断以及只读属性测试。未修改 aislop 基线。
- 历史完整包 Q65 自动 QSO 失败时第一帧 wake=418.744 ms、commandGate=0.002 ms，表明延迟出现在命令锁之前。仅凭旧日志无法区分工作线程启动延迟、键控耗时和 CI 虚拟机抢占。已将长运行 PCM 线程前置启动，并在键控成功前等待信号；取消/异常先结束该线程再释放本事务，失败日志增加 worker ready 与 key confirmation 相对目标时间。80 ms PCM deadline、绝对时刻、数据完整性与租约不变。新增键控前取消的集成用例，原有定时波形、键控中取消与人工抢占用例不变。
- 真机 Windows 显示与外部 AF / SDR 时间延迟仍须实际校准；自动化通过不代表射频实测。
