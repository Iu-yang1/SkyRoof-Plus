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
