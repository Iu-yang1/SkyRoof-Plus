# Remote V1.7：MainForm 与 Web 功能迁移验收矩阵

本表区分已经实现的代码、仍然需要迁移的原功能以及验收要求；不能以 UI 可打开替代功能等价验收。

| 模块 | Remote 当前实现 | 尚需实现或验收 |
| --- | --- | --- |
| 主窗口布局 | 复用 DockPanel、UiSettings XML、稳定面板 ID、独立布局文件和缩放；原 MainForm 提供远控设置入口 | 独立模式设备启动、停止和媒体释放已迁入 LegacyStationRuntime；原 MainForm Context 和硬件调用尚未全部剥离；桌面布局保存恢复需实际 Windows 验证 |
| 电台与频谱 | 远控工作台 CAT、频率/模式/PTT、音频、频谱和设备状态，Web 可重新打开面板 | 原窗口全部设备特定参数及原生高性能绘制逐项回归，真实硬件验收 |
| 卫星与旋转器 | 共享 Station 轨道跟踪、方位/仰角、手动控制与停泊；站端过境任务队列、优先级、完成当前过境策略、自动录音、可选重启恢复；桌面和 Web 队列入口 | 原 SatelliteGroups、Timeline、QsoScheduler、AutoSelector 的所有操作等价性、重启与录音端到端测试 |
| 数字模式 | 共享 Station 原生 FT4、FT8、Q65、MSK144、WSPR；独立任务；Web 离线 WAV 解码及 Q65 多时隙分析 | 原 CW、SSTV、遥测的全部交互和参数逐项比较；离线分析真实样本回归 |
| 摄像头与 SDR | Web 已有摄像头和 SDR 操作入口 | 双端设备配置及全部操作等价验收 |
| 日志 | 共享 Station SQLite、ADIF 解析、事务导入、桌面旧 ADIF 目录迁移；Web 查询与 CAT 填充 | 已增加 SQLite 变更日志、墓碑、乐观并发编辑与双端编辑/QSL；旧 Logger DLL 无通用同步协议；历史对账仍需操作员触发 |
| Wavelog | API v2 按远端 ID 拉取新增 QSO，按本地 revision 推送，持久化双向游标与去重状态 | 新增稳定 ID 绑定、三方合并、PATCH/DELETE、按呼号和网格区分 profile；实际站点、多 profile 与其他提供商仍需验收 |

## 离线分析

Web Q65 接收面板中的 OFFLINE DIGITAL WAV ANALYSIS 支持本地 48 kHz PCM16 WAV 文件、偏移、左右声道选择和五种数字模式。Q65 多时隙使用当前接收配置，可按相同时序奇偶性提取样本；分析与实时 RX 解码上下文隔离。浏览器测试验证样本提取和传输，打包后的媒体集成测试验证实际 Station DSP 解码。反向代理如限制大请求体，需要按 Q65 分析的实际样本量配置。

## Wavelog 配置

在 Station 进程环境设置：

- SKYROOF_WAVELOG_QSO_URL：完整 API v2 QSO URL，例如 https://your-wavelog.example/index.php/api/v2/qso
- SKYROOF_WAVELOG_TOKEN：有对应 QSO 读写权限的令牌，仅由站端保存
- SKYROOF_WAVELOG_PROFILE_ID：目标 station profile ID
- SKYROOF_WAVELOG_STATION_CALL：对应台站呼号
- SKYROOF_WAVELOG_SYNC_SECONDS：可选正整数秒数；未配置时仅通过桌面或 Web 手动同步，避免意外向外部账户写入。

自动和手动新增同步共享串行执行门，单轮有分页及结果统计。历史修改另用 ReconcileExternal 接口；它与新增同步串行执行，但不提供跨站点原子事务。配置与协议细节见 [原生客户端设计](remote-native-client.zh-CN.md)。

## 验收

以对应提交的 Compile Check、Remote Authenticated Host Station Device E2E、Remote Dockview Browser Interaction Smoke、Remote Media Service PCM16 IPC Integration、Remote V1 Multi-Process Development Package 和 aislop 结果为准。开发提交已触发这些检查不代表已经通过。未完成的模块不以替换原 MainForm 或移除旧功能作为迁移手段。

## 本轮 P0–P2 增量

- 调度任务在 Station 中执行，不依赖浏览器或桌面在线。UTC 时间窗由过境预测产生，队列按优先级选择，支持完成当前过境再切换。可选重启恢复只重新评估当前 UTC；不补发过去的操作。
- 日志编辑使用 expected/replacement 比较与事务提交；删除使用 tombstone，避免旧副本复活删除记录。旧 SQLite 数据迁移至变更日志，桌面备份和 Web 增量视图消费更新及删除。
- 多 profile 配置使用 SKYROOF_WAVELOG_PROFILES（JSON 数组，例如 [{"id":1,"call":"K1ABC","grid":"FN42"},{"id":2,"call":"K1ABC","grid":"FN31"}]），或沿用单 profile 环境变量并设置可选 SKYROOF_WAVELOG_STATION_GRID。匹配区间不得重叠；各 profile 独立游标。
- Wavelog reconciliation：选择本站 QSO ID、profile ID，远端 ID 可省略（需唯一匹配）。PREVIEW 只读，MERGE 使用已记录的共同基线判断单边修改与冲突；PREFER STATION/WAVELOG 显式解决差异。远端 404 不自动删除本站记录；已删除的本站 ID 可继续用于对账。远端 API 未暴露的字段保留；不伪造 LoTW/eQSL 确认。远端未提供原子 CAS，因此写后读回检查不等于跨系统事务。
- Provider 接口已抽象，但当前仅有 Wavelog 实际双向同步实现；旧 Logger DLL、TQSL 仍按各自协议使用，不计为等价同步后端。
- 测试新增 ScheduleChecks、LogbookMutationChecks、WavelogReconcileChecks；实际通过状态以对应 CI 为准。完整原 MainForm 迁移、全部 CW/SSTV/遥测交互等价、历史批量自动对账、第二日志提供商及实机/实际 Wavelog 验收尚未完成。
