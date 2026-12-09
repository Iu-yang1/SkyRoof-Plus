# Offline Telemetry Decoder V1.1 — implementation ledger

目标 v.2.0.4；基线 v.2.0.3 (3c164a6)。全部 P0–P2 属于同一交付范围。离线工作台与卫星遥测同级、独立布局、复用目录与协议选择，离线任务不得调用真实设备控制或实时 KISS/ARICA-2 事务。

## 顺序 1：离线 DSP 与任务生命周期

- Foundation: ReplayIqReader，流式读取 RIFF stereo PCM16/Float32、raw CF32/CS16/CU8，显式格式、字节序及 IQ 交换，按样本定位。
- IqChannelizer 保留原双参数实时构造函数；新增可配置通道带宽及有理比例上/下采样，保持 NCO 和 FIR 状态。48 kHz 零偏移默认旁路，避免不必要滤波。
- ReplayRunControl: Ready/Running/Paused/Cancelling/Completed/Cancelled/Failed；协作式数据块边界暂停；单调时钟倍速回放（0 为最高性能，正数为速度倍数）。
- TelemetryReplaySession: 冻结协议配置，创建独立 TelemetryModem；区间解码、可配置预读、复共轭、固定频移、进度、取消及 EOF FIR drain/Flush。区间变化新建 Attempt；不将离线输入注入实时会话。
- ReplayFrame 记录消费位置及基于解码器 TimeSeconds 与 FIR 群延迟的相对时间估计，非精确 RF 帧起点。预读期间取得的媒体同步状态可能影响所选区间的产品。

## 顺序 2：共享字段、业务与归档

- TelemetryFrameFields 抽取远程实时接收器原有 AO-73/FUNcube、UNNE-1B、ASRTU-1 字段分派，实时与离线调用同一方法。
- TelemetryReplayArchive 按 SessionId/RecordingId/AttemptId 归档 JSONL 帧、最终媒体产品和配置。没有可信录制起点时 capturedUtc=null；有起点时是解码器相对时间推算值。取消/异常不写正常完成标志。
- ARICA-2: CRC-valid 外层帧独立进入 Arica2CaptureSession；消息仅作为历史记录，图像保留冲突证据、同一尝试内的关联依据、原始 KISS 证据及连续/部分 JPEG 候选。没有独立 JPEG 验证时不标记为已验证。跨录制联合恢复仍属 P2。
- UNNE-1B Type 15: 37-byte、0xFC、无 CRC 的语音帧仅在共享 CODEC2 assembler 输入中将头适配为 HADES-SA 0xB3；原始帧、CRC 和卫星身份不变。复用 700C 35-byte XOR、十个 28-bit frame 与缺包处理，不复用 HADES-SA 图像协议。
- UNNE 语音格式依据：N6RFM/HADESx-Decoder pinned corpus commit 238386904c44a60657bac0039c2edb681446d2c0 的 docs/voice.md；与 VE3NEA.SkySignals-Plus pinned commit 72137519f9f4d59ebbc3fc0a788405ce2e2e37f5 的 Codec2Variant.HadesSa700C/Codec2Source 核对一致。
- SSTV 复用现有原生 IQ 流式 decoder（VIS/无 VIS 的同步检测及最终图像）；独立 AF managed controls、人工模式与完整媒体区间语义尚需接入并验证。

## 测试

- Foundation simulation runner 注册 IQ reader、12/44.1/48/50/192 kHz 通道化数据块连续性与幅度、任务暂停恢复/取消/倍速测试。
- DSP 命令：--telemetry-replay-test <corpus>，真实 UNNE Type 1/14 CRC 和字段、4096/257 samples block 一致性、Type 15 WAV、ARICA-2 CRC 门控/冲突/消息独立归档回归。
- .github/workflows/remote-telemetry-iq.yml 接入新增回归命令，复用已有实录数据下载与 pinned SkyTlm 构建。
- 独立 Python 数值模型检查五个输入采样率的输出计数及 500 Hz 幅度（0.99994–1.00003），不是 C# 运行验收。
- 当前环境无 dotnet/aislop、无法直接克隆仓库；以上新增 C# 测试、Windows 构建及真实 IQ 回归未运行。全量 CI 按约定在完整 P0–P2 后执行。

## 未闭合

顺序 1–2：真实 IQ 样本及 Windows 编译、速度/暂停/范围的端到端等价性、精确媒体区间与帧时间语义、录制事件元数据自动接入、SSTV managed 控制的 IQ 路径、长时间内存/实时并行基准。历史多普勒/AFC、RF64/SigMF/Real IF、跨分段连续性、SIMD 多级抽取属于后续专业分析与性能工作。

顺序 3–6：Station/DSP/Host replay API、录制库及分块上传、Legacy/Station/Remote/Web 独立工作台、频谱瀑布及区间选择、任务持久化、多信道/批量/参数比较、多录制 ARICA-2 联合恢复、真实 IQ/性能/完整 CI/发布。

本台账仅记录代码实施及验证证据，不将未经执行的回归视为通过，不修改 master 或历史 release。
