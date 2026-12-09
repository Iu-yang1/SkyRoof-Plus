# Offline Telemetry Decoder V1.1 — implementation ledger

目标 v.2.0.4；基线 v.2.0.3 (3c164a6)。全部 P0–P2 属于同一交付范围。离线工作台与卫星遥测同级、独立布局、复用目录与协议选择，离线任务不得调用真实设备控制或实时 KISS/ARICA-2 事务。

## 首批代码
- Foundation: ReplayIqReader，流式读取 RIFF stereo PCM16/Float32、raw CF32/CS16/CU8，显式格式、字节序及 IQ 交换，按样本定位。
- DSP: TelemetryReplaySession 创建独立 TelemetryModem，冻结配置，独立回调并执行 EOF Flush；回调样本位置是消费进度而非精确帧起点。
- Foundation simulation: IQ reader regression，注册到现有 simulation runner。

## 待完成
P0: SkyRoof/Station 特有 WAV 元数据、重采样完整范围、任务状态/速度/暂停/取消控制器、归档、字段解析及 ARICA-2 独立证据恢复、Legacy/Station/Remote/Web 工作台和 API。
P1: 频谱/瀑布、区间重解码、SigMF/RF64/real IF、历史轨道及 AFC、录制库及分块上传、持久化、中英文布局。
P2: SIMD 多级抽取、并行多信道/批量/参数比较、多录制 ARICA-2、真实 IQ/性能/CI 全面验收。

当前代码尚未编译或运行；不构成 P0 完成或发布。开发阶段使用 [skip ci]，完整 P0–P2 集成后运行 Windows Release/xUnit/端到端/UI/Recorded IQ/aislop/多进程包验证。
