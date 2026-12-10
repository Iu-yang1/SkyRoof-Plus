# Offline Telemetry Decoder V1.1 — implementation ledger

目标 v.2.0.4；基线 v.2.0.3 (3c164a6)。全部 P0–P2 属于同一交付范围。离线工作台与卫星遥测同级、独立布局、复用目录与协议选择，离线任务不得调用真实设备控制或实时 KISS/ARICA-2 事务。

## 顺序 1：离线 DSP 与任务生命周期

- Foundation: ReplayIqReader，流式读取 RIFF stereo PCM16/Float32、raw CF32/CS16/CU8，显式格式、字节序及 IQ 交换，按样本定位。
- IqChannelizer 保留原双参数实时构造函数；新增可配置通道带宽及有理比例上/下采样，保持 NCO 和 FIR 状态。48 kHz 零偏移默认旁路，避免不必要滤波。
- ReplayRunControl: Ready/Running/Paused/Cancelling/Finalizing/Completed/Cancelled/Failed；协作式数据块边界暂停；单调时钟倍速回放（0 为最高性能，正数为速度倍数）。
- TelemetryReplaySession: 冻结协议配置，创建独立 TelemetryModem；区间解码、可配置预读、复共轭、固定频移、进度、取消及 EOF FIR drain/Flush。区间变化新建 Attempt；不将离线输入注入实时会话。
- ReplayFrame 记录消费位置及基于解码器 TimeSeconds 与 FIR 群延迟的相对时间估计，非精确 RF 帧起点。预读期间取得的媒体同步状态可能影响所选区间的产品；媒体保存起始坐标和 MayIncludePreRoll，未知起点不伪造。录制起始 UTC 和采样率可从录制事件元数据导入（显式设置优先）。

## 顺序 2：共享字段、业务与归档

- TelemetryFrameFields 抽取远程实时接收器原有 AO-73/FUNcube、UNNE-1B、ASRTU-1 字段分派，实时与离线调用同一方法。
- TelemetryReplayArchive 按 SessionId/RecordingId/AttemptId 归档 JSONL 帧、最终媒体产品和配置。没有可信录制起点时 capturedUtc=null；有起点时是解码器相对时间推算值。取消/异常不写正常完成标志。
- ARICA-2: CRC-valid 外层帧独立进入 Arica2CaptureSession；消息仅作为历史记录，图像保留冲突证据、同一尝试内的关联依据、流式原始 KISS 证据及连续/部分 JPEG 候选；取消的 attempt 也保留已接收证据，不标记正常完成。没有独立 JPEG 验证时不标记为已验证。跨录制联合恢复仍属 P2。
- UNNE-1B Type 15: 37-byte、0xFC、无 CRC 的语音帧仅在共享 CODEC2 assembler 输入中将头适配为 HADES-SA 0xB3；原始帧、CRC 和卫星身份不变。复用 700C 35-byte XOR、十个 28-bit frame 与缺包处理，不复用 HADES-SA 图像协议。
- UNNE 语音格式依据：N6RFM/HADESx-Decoder pinned corpus commit 238386904c44a60657bac0039c2edb681446d2c0 的 docs/voice.md；与 VE3NEA.SkySignals-Plus pinned commit 72137519f9f4d59ebbc3fc0a788405ce2e2e37f5 的 Codec2Variant.HadesSa700C/Codec2Source 核对一致。
- SSTV 默认复用原生 IQ 流式 decoder；离线选择 managed controls 或人工模式时，经跨块连续 FM 鉴频进入现有 AF raster。EOF 保存已解出的行，不虚构缺失行；原生和 managed 产品携带可用起始坐标。实际图像回归仍待 CI 验证。

## 测试

- Foundation simulation runner 注册 IQ reader、12/44.1/48/50/192 kHz 通道化数据块连续性与幅度、任务暂停恢复/取消/倍速测试。
- DSP 命令：--telemetry-replay-test <corpus>，真实 UNNE Type 1/14 CRC 和字段、4096/257 samples block 一致性、Type 15 WAV、ARICA-2 CRC 门控/冲突/消息独立归档回归。
- .github/workflows/remote-telemetry-iq.yml 接入新增回归命令，复用已有实录数据下载与 pinned SkyTlm 构建。
- 独立 Python 数值模型检查五个输入采样率的输出计数及 500 Hz 幅度（0.99994–1.00003），不是 C# 运行验收。
- 当前环境无 dotnet/aislop、无法直接克隆仓库；以上新增 C# 测试、Windows 构建及真实 IQ 回归未运行。顺序 1–2 收敛后通过独立 PR 运行 Windows 编译、相关回归与质量门禁，确认通过后再开展顺序 3–4；完整 P0–P2 的最终全量验收仍留在发布阶段。

## 未闭合

顺序 1–2：真实 IQ 样本及 Windows 编译、速度/暂停/范围的端到端等价性、媒体时间估计及 SSTV managed 路径的实际图像回归、长时间内存/实时并行基准。历史多普勒/AFC、RF64/SigMF/Real IF、跨分段连续性、SIMD 多级抽取属于后续专业分析与性能工作。

顺序 3–6：Station/DSP/Host replay API、录制库及分块上传、Legacy/Station/Remote/Web 独立工作台、频谱瀑布及区间选择、任务持久化、多信道/批量/参数比较、多录制 ARICA-2 联合恢复、真实 IQ/性能/完整 CI/发布。

本台账仅记录代码实施及验证证据，不将未经执行的回归视为通过，不修改 master 或历史 release。

## 顺序 3–5 增量实施检查点

- PR #264 的 3b59780 验收：Compile、Foundation、集成打包等 7 项成功，Recorded IQ 的 Type 1/14、ARICA-2 成功，但 Type 15 六分包 WAV 失败；aislop 6 项新增告警。修复 UNNE 离线编号组装、拆分 ReplayDecodeWorker、移除暂停门空值断言和 IQ 循环告警，待复测。
- 独立 telemetry_replay.proto：Station 导入、文件检查、任务/状态/控制、结果页、频谱和 artifact 流；私有 DSP 接口只接收 Station 解析的本地路径。Station 上传块为 1 MiB，按录制 ID 和 offset 续传，原文件不覆盖；任务 manifest/status 和独立 archive 持久化。
- Web Dockview 独立 Offline Telemetry 工作台：复用目录/协议 editor、录制库和上传、区间/速度/手动频移、暂停/停止、历史/结果/媒体下载、可点击频谱调谐；与实时控制隔离。
- ReplayFrequencyTrack/Mixer 支持样本索引线性频率轨迹及连续相位校正；ReplaySpectrum 对完整选定区间逐 FFT 扫描、峰值时间聚合；Foundation 加入扫频与短突发回归。
- 中间检查点 538315b：Foundation Simulation、Recorded IQ（包括 Type 15 WAV）、Recorded RF、Web build、Dockview smoke、Host authentication、Authenticated Host Station Device E2E、Named Pipe IPC 等通过；aislop 报 StationTelemetryReplayService 长度告警，已抽取共享工厂并改显式构造函数；Compile Check 编译成功但 2289 项测试中既有 CW satellite interlock 测试超时一项，未更改其测试条件。


## 四端工作台及 RF64 检查点

- Station Desktop 和 Remote Desktop 使用同一 OfflineTelemetryWorkspace，通过 StationIpcClient 的独立 replay RPC 访问 Station。Native Host 代理支持权限检查与分块产物传输。
- Legacy Standalone 在 View 菜单添加 OfflineTelemetryPanel，直接打开操作员选择的录制，复用 ReplayAttemptFactory、ReplayRecordingStore、DspReplayJobs 和共享 DSP 代码，不启动 Station/Host。独立保存目录，卫星和协议通过本地 SatNOGS resolver 读取，不变更实时选星。
- Web 和桌面共享既有翻译目录的新增工作台文案。桌面支持独立目录搜索、配置 JSON、区间、速度、频偏、瀑布调谐、结果与产物导出。
- RF64 stereo IQ WAV：读取 ds64 的 64 位 RIFF/data 大小，支持 PCM16/Float32 和样本定位，增加小型合成 RF64 夹具回归。实际大于 4 GiB 文件、其他扩展 chunk 尚未验收。
- 最终新增桌面/Standalone、RF64、共享工厂和 Native RPC 改动尚未通过 CI，不将中间检查点结果等同于最终验收。
- 未完成：真实离线 RPC/Web/WinForms 全链路专项用例；历史 Orekit 自动轨迹、离线 AFC、SigMF、Real IF、跨分段、多信道、批量与参数对比、多录制 ARICA-2 联合恢复、SIMD 多级抽取、实录长时间性能与完整发布验收。保持原计划，不降低验收范围。


## 顺序 3–5 第二次收敛检查点

- 21ea287 的真实 Recorded IQ、RF64 Foundation 回归、Web 构建和 aislop 已通过；Windows Compile Check 编译通过，2287/2289 项测试通过，两项 RemoteDesktopUiSmokeTests 因旧断言为 11 面板、新实现为 12 面板失败。更新面板数量和唯一 layout key 验收，新增离线按钮、双语、无 PTT 控件断言，未删除原有业务测试。
- Station 录制身份由文件路径/长度/最后写入时刻稳定生成，上传仍使用客户端 recording ID。状态原子写入、读端 FileShare.Delete，DSP 终态状态写入后才返回终态，避免历史与实时状态竞争。
- 独立 ReplayChecks 接入真实四进程 Host/Station/Device/DSP E2E。测试混合本地 IPC 与 HTTP 分块上传和重复块、Native WAN 检查、频谱、暂停/恢复/停止、共享 Session 下独立 Attempt、终态历史/归档导出及无 PTT 变化；合成 6 kHz 复数 tone 用于服务与频谱，不代替已通过的真实 UNNE IQ 解码回归。
- ReplayHistoricalDoppler: 明确提供历史 TLE、录制 UTC、地面站、载频和固定或样本索引中心频率轨迹。调用现有 IOrbitBackend 生成冻结频偏，默认 1 s 结点，使用 f_rx = f0(1-v_r/c)；已补偿录制仅计算名义载频与录制中心差，禁止同时提交显式频偏轨迹。共享 Factory 用于 Standalone 和 Station；Web/WinForms 配置入口。E2E 使用已存在的历史 NORAD 5 TLE 夹具验证轨迹变化及已补偿路径。当前支持历史 TLE，不自动选择历史 OMM/OEM。
- 支持显式导入 SkyRoof RecordingEvents .json 及 SigMF .sigmf-meta；SigMF cf32_le/be、ci16_le/be、cu8 单通道连续数据，整数采样率、UTC 与 capture 频率。参考 https://github.com/sigmf/SigMF 。多 capture 信息保留；存在 global_index 不连续的数据当前需拆成连续段，避免错误时间坐标。非 conforming header/trailing bytes、多通道交织暂不支持。
- Real IF：48 kHz mono PCM16/Float32 WAV，12 kHz 中频，复数重建使用与既有实时转换器相同的 129-tap Hilbert 系数，离线文件前后样本对齐避免 64 样本群延迟；读块大小和 seek 不改变结果。新增 SigMF/Real IF 合成夹具。Web、桌面已暴露格式入口。
- StartBatch 和 Compare 跨四端：同一 Session 下多个独立配置/录制尝试，失败按条目返回；比较使用分页 JSONL，给出 CRC valid/failed/unverified、平均有效帧 SNR、媒体数及冻结调谐参数。两端提供频偏 sweep；服务契约支持多录制或不同协议组合。E2E 新增两条并行尝试及比较断言。当前每尝试独立读文件，不等同于单次读取共享通道化或有持久调度队列的批任务。
- 尚未闭合：最新构建、专项 E2E、aislop 验收；跨缺口/不同采样率/中心变更的连续分段状态机；离线 AFC；单次读多信道共享通道化、多录制 ARICA-2 联合恢复；SIMD、多级抽取和 GB 长录制吞吐/并行实时接收性能。历史轨迹 JSON UI 仍需更完整的结构化输入和预览。不得在这些完成前宣称 P0–P2 完整验收、合并或发布。


## 第三次收敛：实机验收候选

- d2cdc24 的 Windows Compile Check、四进程 E2E、Foundation、Recorded IQ/RF、Web 和浏览器 smoke 已通过；aislop 仅 OfflineTelemetryWorkspace.cs 488 行告警，已拆为布局/录制与 Attempt 生命周期 partial。
- AFC：可选离线频谱预扫描，围绕手动偏移/历史频率轨迹在指定搜索区间计算超噪声功率中心、置信度、短时保持与回退；报告与实际应用的频率结点写入 attempt.json。不是协议同步锁定或 CRC 保证，强邻频可能影响估计。默认关闭。
- 分段：相同采样率、中心与显式连续性组成同一 IQ 源，跨文件保持 modem、NCO、FIR 状态；缺口、重调谐、采样率变化在同一 Session 内创建新 Attempt，分别保存 UTC，不补造样本。新增真实 UNNE 分割前后 CRC 帧等价测试。
- 共享读源：同组所有 cursor 先注册再运行，256 × 4096 CF32 样本的 LRU（约 8 MiB/活动录制源）；锁步时共享物理读取，滞后超过缓存范围允许重新读取，避免暂停任一信道阻塞其他信道。状态记录 sourceReadSamples/sharedCacheHitSamples，新增基础及真实四进程测试。不宣称任意进度差均严格一次读盘。
- ARICA-2：选定已完成归档，按 Attempt+command 分离候选，仅 CRC 有效外层图像包进入恢复；要求两个高多样性重叠包且无冲突，输出新派生归档和源证据索引。原归档不变；JPEG 候选/部分恢复不得标为独立验证通过。
- 离线专用 SIMD FIR 和 2:1 多级半带抽取，累加源时间群延迟；实时路径保留原构造参数及标量行为。新增 192/384 kS/s、1 MS/s 块边界与混叠测试。
- 新增 --telemetry-replay-benchmark，实际生产 modem/归档测速，包含录制时长、wall/CPU、实时倍数、峰值工作集、堆/分配量、物理读取与 CRC 有效帧数；不将合成或未执行数据当作实测。
- 最新 CI 与实机仍未验收；不合并、不发布 v.2.0.4。单次读取共享缓存不等同于严格锁步的通道化流水线，自动 AFC 不等同于弱信号协议级锁定；同一录制的异采样率/断续段用独立 Attempt 保留真实时间边界。长文件、真实信号条件下的吞吐、同时实时接收不丢帧需测量。
- 实机操作见 [离线遥测实机验收指南](offline-telemetry-hardware-acceptance.zh-CN.md)。

## 顺序 6：V2 工作台与卫星专用业务解析收敛（2026-12-09）

- PR #264 / 9001668 为隔离的 CI 基线，功能继续在 feature/offline-telemetry-v2-payload 暂存；不得为了新开发取消在途验收。基线检查时 16/20 成功、3 运行中、1 aislop 失败。Authenticated E2E 已通过；Compile、UNNE 实录 FSK、集成打包待终态。aislop 19 项新告警、0 errors，保持原基线，不以豁免代替整改。
- V2 目标仍为 A 布局、1440×900 逻辑像素/工作区域适配、常驻信号与播放器、按需右侧 Inspector；历史列表虚拟化、布局持久化、趋势和轨迹编辑已提交但需新构建及实际 UI 验收。
- P0 业务分层：PHY/FEC/deframer 与业务解释分离；对每个 deframer 输出先保存不可变原始字节及元数据，再解析。原始帧指解码链路层字节，不能冒称完整空口比特流；不伪造 FCS/UTC。CRC true/false/null 与业务状态独立，null 表示底层未提供校验结论。
- P0 路由：NORAD、遥测频道、封装、包类型、协议版本共同选择定义。沿用 pinned SkyTlm Registry、专用 UNNE/FUNcube/ASRTU、ARICA 业务解析；通用帧头不等于工程字段。禁止猜测未知协议；保留原始帧。现有 name/value 消费端兼容；先提供保守的 fields-available/unparsed/parser-error/crc-failed 状态，只有经过长度及包型验证才能标记完整解析。
- P0 归档：新增原始流 raw-frames.jsonl（先于业务解析），保留 frames.jsonl 作为现有结果流；稳定 frameIndex 关联两者，保留帧来源、长度、HEX、CRC、时间、SNR/CFO/纠错。业务解释异常应留下状态和原始证据，不得中断后续正常帧。旧归档兼容，未产生原始流时仍可读取旧 frames.jsonl。
- P0 UI：桌面、Web、远程与本地共用状态语义；未知业务或 CRC 错误默认显示 HEX/ASCII，而非空仪表盘；原始帧、已知字段和信号质量始终可切换。解析错误不能把 CRC 正常帧计为解码失败。
- P1 Schema：独立 parserId/version/source、帧类型、字段 ID、显示名称、原始值、标定数值、单位、字段范围、分组、部分/完整状态；趋势按卫星/频道/包型/字段 ID/单位分组。Registry 当前按 NORAD 单定义及截断后部分字段的限制需逐步消除；导入可校验定义且可追踪版本。
- P1 导出：单帧 HEX/ASCII/BIN、带边界的批量 JSONL、适用协议 KISS、结构化 CSV；仅有合适链路层封装时 PCAP。历史原始帧重新解析生成独立派生结果（原始 frameIndex 与解析器版本），不重新解调、不覆盖原证据；保留旧归档兼容。
- P2 定义编辑器、字节范围双向高亮、逐卫星/频道/包型覆盖率及可追踪的实录或公开样例夹具，明确区分信道支持、帧头识别和业务支持。
- 原工作台未完成：运行中 seek 采用明确的区间重启/预读及新 Attempt，不能伪装成原 modem 无缝跳转；高级分析独立工作区、分段/联合恢复交互、Web 统一、长时吞吐与 DPI 实机验收仍在主线范围。
- 验收矩阵：未知 NORAD+已知封装、未知包型、CRC 失败、无 CRC、截断字段、定义异常、ARICA 媒体、UNNE Type 1/14/15、AO-73、ASRTU；原始/结果流关联与字节等价、历史重解析不改原始哈希、旧客户端兼容、双语 UI、真实 IQ/E2E、aislop、最终集成打包。未执行不得标为通过。

### 质量门禁整改（9001668 报告）

- 布局与工作台两个文件过长：拆分会话配置、布局、时间轴、目录/录制管理。
- ReplayCandidateRecovery、TelemetryReplaySession、ReplayAfcEstimator、ReplayAutoTune 参数数量：用实际领域参数类型收敛，保持数值和候选行为。
- Web useReplayRecording/useReplayWorkbench 过长、replayFrameMerge 冗余展开：拆职责并保留浏览器交互验收。
- ReplayCandidateRecovery、ReplaySpectrumTap 同步等待；Corrections 误报或同步调用需逐项核对；Unne1bDeframer、TelemetryReplayArchive 循环；Layout、CatalogTelemetryResolver、SatyamlReplayProfiles 空值断言；候选恢复注释。区分真正缺陷与风格告警，不能通过更改基线隐藏。

### V2 业务解析第一批集成检查点

- 9001668 最终 19/20 工作流通过，Compile、真实 UNNE IQ FSK、四进程 E2E、Integrated Multi-Process Package 均成功；仅 aislop 19 项新增告警未通过。保持原质量基线。
- 原始流先于解析写入 raw-frames.jsonl；保留 frames.jsonl、关联 frameIndex、卫星及频道元数据、解码链路层 HEX、三态 CRC。新增原始流分页及 artifact，桌面 HEX/ASCII、复制、BIN 导出，Web 解析状态及原始归档入口。业务字段异常隔离不等于所有媒体状态机异常隔离。
- TelemetryFrameFields.Read 为远程实时/离线共享解释接口：专用 UNNE、FUNcube、ASRTU 与通用链路头来源标识；Registry 按已登记 NORAD 选择，USP 不再仅按 framing 猜测未登记卫星的业务结构，且避免已识别封装不匹配时套用定义。显式导入的定义必须匹配归档 NORAD；当前尚不具备完整的多频道/多协议版本注册表。
- 业务状态增加 unknown-packet 和 header-only；fields-available 不声称完整。定义内容的序列化 SHA-256 为定义指纹，专用解析器记录当前程序集版本（不等同于卫星协议文档版本）。兼容 name/value，附加 fieldId/source/unit/numericValue/rawValue，后者在底层未提供时为 null；原生适配器从明确数值文本提取数值，不宣称原始 ADC。趋势按解析器、包型、字段及单位隔离；完整字段位范围、原始线值和截断状态待 SkyTlm 进一步扩展。
- 历史业务重解析：桌面 Analysis tools -> Reparse archived frames，选择已结束的任务、使用当前定义或导入匹配 NORAD 的 JSON，读取 raw-frames.jsonl（旧归档回退 frames.jsonl），以独立 JSONL 输出。读取归档 profile，不重新解调、不重建媒体，不覆盖现有文件；临时文件完整写入后原子移动，失败/取消不发布部分结果。远程桌面通过已有 artifact API 下载到本地临时目录，以客户端解析器重新解释。DSP CLI: --telemetry-reparse <archive-directory> <new-output.jsonl> [definition.json]。Web 历史重解析入口、派生归档导入/管理及长期协议定义管理待完成。
- 新增合成未知 NORAD、CRC 三态、归档实时可读、原始/结果索引和 HEX 等价、导入标定定义重解析、原始文件不变、定义异常隔离测试；E2E 新增 raw-frames RPC/HTTP，桌面 smoke 新增重解析及原始导出控件。以上新增测试尚未执行。
- 质量整改：将 Inspector/目录逻辑拆为 partial，去除布局两处空值断言、SatYAML 目录空值断言、Web Set 冗余展开。其他已知告警及本次新增告警待完整 aislop 结果逐项整改，不更新 baseline。
- 未完成：完整按频道/版本/包型匹配及协议覆盖率，原始字段值/位范围/部分解析准确状态、KISS/PCAP 条件导出、派生结果工作台、定义编辑器、媒体异常隔离、运行中明确重启型 seek、独立高级分析区、Web 布局统一、实机 DPI/长录制验收。不能以本检查点宣称 V2 交付完成。

### V2 工作台、协议定义库与回放跳转集成检查点

- 基线 376e9c8：20 项 CI 中 13 成功、7 失败。Recorded IQ、Authenticated E2E、Integrated Package 等 DSP 发布失败；Recorded IQ 日志明确为 TelemetryReplaySelfTest.cs 的 CS0136（局部 count 重名），已改名 rawCount，保留测试。aislop 由 19 项新增告警降至 12 项，0 errors；未修改基线。
- 桌面/远程桌面：时间轴选择跳转目标，Jump playback 执行明确的停止、等待终态、同 Session/Recording 新 Attempt；使用开始时冻结的 ReplayStart，保留旧结果，默认预读恢复解码上下文。仅对当前具备冻结配置的单录制活动任务执行；多录制组的跳转语义尚未实现，不自动停止其他任务。可定位历史帧时核对 recordingId。跳转后重新开始播放，并非原 DSP 状态的无缝 seek。
- Web：频谱与播放器常驻；结果页保留所有已读帧、200 帧分页、按需右侧 Inspector（窄屏改上下排列）、固定详情、结构化字段/HEX ASCII/信号质量、复制 HEX 和 BIN 下载。Web 同样使用冻结配置执行显式 Jump playback，保留原 Attempt；暂不支持恢复页面前已运行的任务的冻结请求。
- 桌面本地 ReplayDefinitions 目录持久保存导入的 JSON 原文件，按内容 SHA-256 文件名区分版本；列表可按历史任务 NORAD 过滤，检查默认/分派布局与继承循环，支持导入、选择、导出。显式选择用于历史业务重解析，不擅自覆盖现有实时 Registry；尚未实现图形化字段定义编辑或多频道/协议版本自动注册。
- 派生结果通过独立可重开的虚拟列表查看器呈现，支持字段、解析状态、原始 HEX/ASCII，重解析完成可直接查看；不会替换活动解码任务。桌面当前仍将已读结果行保存在内存，Web 同样保留已读帧；磁盘分页、长录制性能需进一步验收。
- 异步整改：CRC 候选试验不再同步阻塞 ProcessAsync，ReplayDecodeWorker 和 ReplaySpectrumTap 采用 IAsyncDisposable 并等待显示队列排空。归档回调、候选证据、FSK 搜索与 AFC 几何参数聚合；清除历史编辑器 Result 命名误报、FFT 行索引循环；桌面轮询在 transportIds 变更时不回写过期任务。未修改数值估计阈值和既有回归断言。
- 新增四进程停止/重启区间与历史 Attempt 关联验证，浏览器常驻频谱、右侧详情、HEX 和运行中 Jump playback 操作验证，桌面新增控件 smoke。此批代码尚未经 CI，签名状态未核实；不宣称全部质量告警已关闭。
- 剩余：完整多频道/版本路由、业务定义覆盖率与字段原始值/位范围/截断状态、可视化定义编辑、Web 业务重新解析与派生文件管理、协议适配 KISS/PCAP 导出、独立高级分析工作区和多录制跳转、Web Hooks 拆分及剩余 aislop、长时间吞吐和 DPI 实机验收。最终所有功能、质量与发布验收仍属于本主线。


### V2 剩余代码集中交付与统一验收（2026-12-09）

- 基线 e3527b8：20 项 CI 已全部结束，18 通过，2 失败。Windows Compile、Recorded IQ/RF、四进程 E2E 和集成打包通过；浏览器 smoke 60 s 超时，trace 显示时间轴遮挡 Scan selected range；aislop 剩余 3 项告警（两个 Web Hook 过长、UNNE 索引循环），0 errors。此次修复实际布局溢出，未强制点击或延长测试超时；拆分 Hook 职责，保持 UNNE 软判决符号翻转数学等价，不变更质量基线。
- TelemetryWireTrace：使用 SkyTlm 位读取及表达式语义追踪原始值、位位置、位宽及数值标定，处理继承、条件、分派和重复字段，短包报告 partial。计算字段和没有可追踪证据的原生业务字段保留 null，不冒充空口位位置。原始帧归档独立于业务及 ARICA 解析异常。
- 显式定义路由：payloadDefinitionJson 与 payloadProtocolVersion 随 ReplayStart 冻结；skyroofRoute 可指定 framing、transmitter、downlinkHz、version、innerTransport。NORAD、封装及显式频道/版本不匹配时报告 route-mismatch；多个 Registry 候选不能唯一选择时报告 ambiguous-definition。原 Registry 的未附频道元数据定义仍是声明式支持，不代表全部频道或包型已实录验证。
- 桌面协议库新增可视化新建/编辑布局及字段表格，支持名称、类型、位长度、位置、标定、单位、字节序；导入定义的其他属性保留，复杂表达式、分派映射、嵌套重复组仍以原定义 JSON 表达。协议覆盖清单读取运行时 Registry 并区分原生解析、仅帧头和已声明定义；不能把定义存在等同于实录业务覆盖。
- 桌面及 Web Inspector 增加字段原始值、位范围及字段与 HEX 双向定位；定位采用实际位范围覆盖的字节，合成字段不提供伪造位置。独立分析窗口复用既有分析、分段及恢复控件。Web 频谱与播放控制保持常驻，避免窄视口重叠；多录制/同组跳转仅替换所选活动 Attempt，保留其他成员，使用持久化冻结 request.json 恢复请求，历史轨迹重新生成。不是 modem 原地 seek。
- 历史重解析：新增 Station/DSP RPC 与认证 HTTP 接口，Web 按 Attempt 保存独立派生 JSONL、列表、字节游标分页、Inspector 与下载，原始证据不修改；Native WAN 转发同步完善。桌面保留既有本地派生结果查看入口。
- ReplayFrameExport：流式 HEX/TXT、CSV、KISS 与 PCAP，暂存后原子移动，报告写入/跳过数。KISS 与 PCAP 仅导出 CRC 有效的外层 AX.25G3RUH 链路帧；PCAP 使用 LINKTYPE_AX25=3 和已有录制 UTC 估计值，不制造 FCS 或缺失时间；CSV 保留原始值/位范围。参考 https://www.iana.org/assignments/pcap/ 。其他封装保留 HEX/JSONL，不冒充 AX.25。新增桌面和 Web 导出入口及 Native RPC。
- 新增合成回归：原始整数/工程标定、截断、协议版本及频道匹配、非字节对齐有符号字段、KISS 转义、PCAP 字节与时间戳；四进程 E2E 新增 reparse/derived/paged results/export/download。上一轮原有真实 IQ 及浏览器验收不删减。
- 本次所有实现中间提交均使用 [skip ci]；最终文档检查点提交不使用该标记，由同一 PR head 触发统一 CI。尚未执行该 head 的编译、动态测试及 aislop，提交签名未核实，不提前宣称通过。
- 实机剩余验收：逐卫星及逐业务包型真实录制验证（公开定义不足时继续保留原始帧）、长时 GB 录制并发吞吐、桌面与 Web 高 DPI/窄屏真实操作、同时实时接收不丢帧。当前已读结果仍驻留内存，虚拟列表及派生流分页不等于活动帧列表严格有界内存；以实测决定后续磁盘索引优化。未合并 master、未发布 Release。


## 复杂定义、原生位域及 GB 级验收（第三阶段）

基线 `ef982aa` 的 19/20 项工作流已通过，aislop 剩余告警继续整改；本轮验收与基线分开，不预先填写通过结果。

- 桌面 TreeView 与 Web 递归编辑器支持 JSON 对象、数组、标量类型、嵌套布局、继承、分派字典、枚举、条件和重复组，表达式使用原有协议语法；不要求手工编辑整段 JSON。桌面新增复杂定义往返等价测试。
- 原生字段提供 `bitSpans`，坐标为已解码帧的 MSB-first 位编号。旧 `bitOffset/bitLength` 仅用于单区间字段。UNNE-1B 交错电源字段使用多区间；FUNcube、ASRTU TM/Space Packet、AX.25、Geoscan v1/v2、ARICA 图像及消息的当前输出字段关联原始位区间。常量、协议名称、未公开业务字段不伪造位位置。现有原生输出字段与完整卫星业务协议不是同一覆盖口径。
- 桌面把完整历史帧 JSON 写入临时磁盘 spool，虚拟列表保存索引与摘要，按需读取详情；Web 按归档游标分页，保存当前页及历史索引，CRC 累计计数独立于当前页。摘要、趋势和索引仍会随帧数增长，不声称整个 UI 严格恒定内存。共享 IQ 缓存淘汰时直接复用块数组。

### 可复现真实录制证据

| 来源 | 卫星或包型 | 验收性质 |
|---|---|---|
| [satellite-recordings](https://github.com/daniestevez/satellite-recordings/tree/952ddfe53f62a150c53559249c83370630254cab) | AO-73、AO-27、AISTechSat-3、Suomi 100 | 前一轮真实接收音频通过，新增包型统计 |
| 同一固定提交 | US01、GOMX-3、Quetzal-1、FACSAT-1 | 新增真实接收音频候选，结果以 CI 报告为准 |
| [CAMRAS SatNOGS IQ](https://data.camras.nl/satnogs/) | ASRTU-1 10736394、Geoscan-1 12389865 | CC BY 4.0，48 kS/s CS16；记录观测 ID 与实际下载 SHA-256，不推定首样本 UTC |
| [HADESx-Decoder](https://github.com/N6RFM/HADESx-Decoder/tree/238386904c44a60657bac0039c2edb681446d2c0/examples/iq) | UNNE-1B Type 1、14、15 | 已有真实 IQ 回归；Type 15 无 CRC，以完整子帧和音频输出判定 |
| 原生映射夹具 | UNNE 其他已有输出包型及其他专用解析器 | 合成字段几何测试，不是新的真实录制证据 |

新增专项 workflow：`Offline Replay Public Corpus and Gigabyte Benchmark`，分别运行公开音频、公开 IQ、GB 级压力测试。公开样本不可下载或没有校验通过帧时测试失败并保留证据，不以合成帧代替。SatYAML 参数参考 [gr-satellites](https://github.com/daniestevez/gr-satellites/tree/main/python/satyaml)。未公开的业务字段继续标为未知；已解码链路帧不能证明全部工程标定正确。

### GB 级压力测试

`scripts/test-replay-gigabyte.ps1` 流式重复固定 UNNE Type 1 真实短 IQ 片段，生成至少 1 GiB CF32，50 kS/s，分别运行单通道和双通道共享源生产解码、归档。重复拼接仅作负载，不计独立 RF 样本，不补造真实 UTC。检查 EOF 样本数、有效帧数量及单/双通道一致性；每 5 秒记录工作集、私有内存、托管堆，并输出总耗时、CPU 时间、累计分配、物理读取、缓存命中、实际实时倍速及运行环境。CI 上传 JSON 报告。此测试不涵盖实时接收并行、UI 渲染或独立长卫星过境；无实测结果前不宣称内存/吞吐达标。


### 第三阶段 CI 整改及长录制补充优化

- `c18999d` 的 21 个 workflow 全部结束，14 通过、7 失败，aislop 已通过。逐个失败 job 的共同根因是 `TelemetryReplaySelfTest.cs:254` 的 CS9035（新增 CCSDS 内层测试漏填 required `Frame.CrcValid`），包括专项 workflow 的全部三个 job，均未进入实际测量。修正为 `CrcValid = null`，保留无独立 CRC 的真实语义，不修改原有测试判据。
- 生产归档原先对所有 CRC-valid 帧累计保存 payload key 和时间，造成随录制帧数增长的内存占用。新增 `ReplaySupplementalIndex`，只索引实际预扫描恢复候选，在主解码过程中标记同 payload 且时间差不超过 0.25 s 的候选；最终按时间补入未匹配候选。无候选时不构造 payload key。不删除任何不同 RF 时间的主解码帧；新增同一 payload 不同时刻及不同 payload 同时刻的回归夹具。桌面共享源显式链接新增模块。
- GB 级压力验收在原有 EOF、CRC 数量一致性之外，增加有效帧按归档顺序的 HEX + LF SHA-256 摘要，单路和双路各自的帧序列摘要必须一致；使用流式 hash，不把全部 payload 留在内存。
- 公开 CAMRAS 索引再次核实两份观测及 48 kS/s CS16 格式。观测的独立 transmitter 元数据尚无法访问，测试仍采用已声明的 SatYAML 链路配置并以实际解码证据判断；不把公开目录中 good 标记视为 SkyRoof 已验证。
- 本轮重新触发统一 CI。尚无新 head 的编译、真实公开录制及 GB 性能结果；不宣称验收通过。未合并 master、未发布 release、未修改 aislop 基线。


### c6c0326 验收结果与整改

- 21 项 workflow 全部结束，18 通过、3 失败。Recorded IQ/RF、UNNE 实录、桌面/浏览器、Q65、四进程认证 E2E 均通过。Integrated Multi-Process Package run 48337216331 的 packaged-e2e 在 Media/SignalBus 测试中的 authenticated FT4 transmit 失败：CAT/gate 准备 1165.142 ms，原预留 800 ms，PCM frame 0 迟到 365.169 ms，线程唤醒误差仅 0.001 ms。将 CAT 准备窗口提前至 1500 ms，PTT assertion 保留原 800 ms 窗口，超过目标时刻不开始新的 PTT assertion，80 ms PCM deadline、原始波形验证及取消/接管/释放测试保留。该准备阶段持有既有 CAT 命令门锁的时间可能增加，需复测 STOP 和接管响应；不将 CI 模拟器结果等同于实机验证。
- aislop run 48337215979：唯一新增告警为 TelemetryReplayArchive 构造函数 7 参数。将 metadata 与 supplemental 封装成 ReplayArchiveContext，保留预扫描去重行为，不修改基线。
- 专项 run 48337215761：GB job 成功。1,074,401,280 bytes，50 kS/s，4 核 Runner。单路 448.669 s、5.9866x、234,512,384 bytes peak WS；双路 463.455 s、11.5912x aggregate、374,558,720 bytes peak WS。每路 783 个 CRC 有效帧，三路有序 HEX+LF SHA-256 相同（3AD45DB08E253D4ACD2FBF47CBFCEBE37414F8225175636A6D0FBB936741B997）。物理读取均 134,300,160 samples；双路缓存命中 134,300,160。累计分配 47,476,052,512 / 94,938,525,136 bytes，尚需降低短生命周期分配；重复短 IQ 不等于独立长 RF 过境，不包含 UI 或实时接收同时运行。
- 公开音频：AO-73 1、AO-27 2、AISTechSat-3 5、Suomi 100 2、GOMX-3 8、FACSAT-1 8 verified frames；US01、Quetzal-1 为零。参考 gr-satellites SatYAML（40ecbe75b642bab3e9d38fa74cc87285158753f7）保留指定 FSK/AX.25 G3RUH/baud，未知频偏与脉冲成形追加有限候选，记录实际成功的参数，失败仍报告零帧。
- CAMRAS ASRTU-1 10736394、Geoscan-1 12389865 下载与全文件回放成功，均零帧。原样本不更换，补充无自动捕获的居中基带、IQ 共轭及 GEOSCAN GFSK 假设；每个尝试独立归档、保留同一真实 IQ 的来源，未通过 CRC 仍使专项 job 失败。观测的具体 transmitter 元数据尚未独立取得，不能认定调制/FEC 本身是唯一失败原因。
- 本次最终提交触发新 CI，尚未确认修复后的通过结果。未合并、未发布、未放宽质量门禁。


### ecdb607 复验及公开录制故障定位

- 21 项 workflow 全部结束，20 通过，仅 48343059488 失败。完整集成打包 48343059510、aislop 48343059198、GB job、Recorded IQ/RF 及 UNNE 均通过。US01 在 FSK deviation=4800 Hz 候选恢复 1 帧；Quetzal-1 各原候选仍为零。ASRTU-1 与 Geoscan-1 原 IQ 的 4/6 个尝试均为零。
- 直接读取固定提交 952ddfe53f62a150c53559249c83370630254cab 的 quetzal1.wav 原始 PCM16：48 kHz mono、40728 samples、RMS 0.09517。独立 nominal 10 samples/symbol 抽样、G3RUH 解扰、NRZI、HDLC 去填充和 CRC-16/X25 解码得到 159 字节（含 2 字节 FCS）真实帧，FCS=0x2A8D，多组抽样相位重复得到同一 payload。无需重新合成 FM IQ 或调整 CRC。已提交 Ax25DiscriminatorRecovery 及显式 fm-discriminator-direct 音频输入路径，保留原模式；回归要求完整 157 字节载荷与独立结果一致，禁用 Chase 修正。它是短 FSK AX.25 音频的补充 nominal-clock 相位搜索，并非通用自适应时钟恢复；尚未接入各客户端输入选择器或证明 IQ 回放性能。
- IQ 仍需定位：新增独立 public-iq-reference job，使用 GNU Radio gr-satellites 5.9.0、固定 SatYAML 40ecbe75b642bab3e9d38fa74cc87285158753f7 对相同 CAMRAS 观测做原始 CS16 IQ 解码，保存源 SHA-256、KISS、日志、抽样 RMS/DC/频谱峰、可取得的观测元数据。参考输出可能为解封后的业务包，不与外层 TM 数量直接等同。参考零帧不视作 SkyRoof 通过；原 public-iq 仍严格失败，未取消原观测或降低门禁。
- 新 C# 实现及参考 workflow 尚未完成远端执行，不能声明三颗卫星均已修复。未合并、未发布。


### 60d9ec2 复验：区分可验证回归与真实 RF 覆盖缺口

- 21 项 workflow 结束，19 通过、2 失败；公开音频 8/8 通过（Quetzal-1 direct discriminator 精确 157 字节载荷、硬 FCS 成功），GB 压测通过（单路 379.703 s、7.074x、峰值工作集 211415040 bytes；双路 403.048 s、13.328x aggregate、376565760 bytes）；集成打包与编译通过。aislop 唯一新增告警为 scripts/test-replay-reference.py 的 python-formatting，已按 Ruff 风格整理，未修改基线。
- 48351843064 的 public-iq-reference job 148474245949 对 CAMRAS 10736394、12389865 的原始 CS16 IQ 均返回 exitCode=0、referencePackets=0，SkyRoof 同样零帧。高 RMS 提示可能存在满幅削顶，但尚未测得 ADC 满幅比例，不能直接判定录制损坏；CAMRAS 目录 good 仅为观测状态，不是已解码的外层帧证明。
- 将同一过境时间的公开 10736393（ASRTU-1）及 12389866（Geoscan-1）纳入两条链路，新增原始采样满幅/近满幅占比，保留实际 hash、KISS、日志和元数据。reference job 首先用固定 quetzal1.wav 的独立已知有效 157 字节载荷作为正控制，若独立参考解码或 KISS 解转义错误则测试失败；未以零输出直接证明参考环境正确。
- PR 的 public-iq 验收改为同一次 workflow 的独立参考对照（requires reference job/artifact）：相同观测、长度、采样率、SHA-256 才可比较。参考输出非零时，SkyRoof 至少恢复一个完整载荷逐字节匹配的 CRC/FEC 有效外层帧，否则为 reference-positive-missed 并失败。下载、参考执行、身份不匹配等错误仍失败。参考及生产同时零帧明确标记 reference-and-production-zero，生产单方出帧但未被独立参考证实则为 production-only-unconfirmed；二者均列入 RF 覆盖缺口，不是卫星正向验收通过。原有直接脚本（不传参考报告）仍严格要求每份录制出帧；workflow_dispatch 默认启用 require_all_satellites_verified，以每颗卫星至少一份 reference-matched 正样本为严格覆盖验收标准。PR 回归门禁与严格覆盖门禁不再混淆。这是基于新增参考证据调整未知样本的断言，并非声称 ASRTU-1/Geoscan-1 解码已修复；两颗卫星的真实 IQ 正覆盖仍待取得。
- 所有已通过的实录、GB、FEC/CRC 和 aislop 门禁保留。当前环境没有 PowerShell、Ruff 或 .NET 工具链且无法下载 CAMRAS 二进制，修改以远端 CI 复验为准。未合并 master、未发布 Release。
