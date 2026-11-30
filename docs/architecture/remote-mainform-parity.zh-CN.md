# Remote V1.7：MainForm 与 Web 功能迁移验收矩阵

本表区分已经实现的代码、仍然需要迁移的原功能以及验收要求；不能以 UI 可打开替代功能等价验收。

| 模块 | Remote 当前实现 | 尚需实现或验收 |
| --- | --- | --- |
| 主窗口布局 | 复用 DockPanel、UiSettings XML、稳定面板 ID、独立布局文件和缩放；原 MainForm 提供远控设置入口 | 原 MainForm 的 Context 及硬件生命周期尚未全部剥离；桌面布局保存恢复需实际 Windows 验证 |
| 电台与频谱 | 远控工作台 CAT、频率/模式/PTT、音频、频谱和设备状态，Web 可重新打开面板 | 原窗口全部设备特定参数及原生高性能绘制逐项回归，真实硬件验收 |
| 卫星与旋转器 | 共享 Station 轨道跟踪、方位/仰角、手动控制与停泊 | 原 SatelliteGroups、Timeline、QsoScheduler、AutoSelector 的多目标计划、优先级及自动录音完整迁移 |
| 数字模式 | 共享 Station 原生 FT4、FT8、Q65、MSK144、WSPR；独立任务；Web 离线 WAV 解码及 Q65 多时隙分析 | 原 CW、SSTV、遥测的全部交互和参数逐项比较；离线分析真实样本回归 |
| 摄像头与 SDR | Web 已有摄像头和 SDR 操作入口 | 双端设备配置及全部操作等价验收 |
| 日志 | 共享 Station SQLite、ADIF 解析、事务导入、桌面旧 ADIF 目录迁移；Web 查询与 CAT 填充 | 旧 Logger DLL 无通用同步协议；历史更新、删除及 QSL 变更需独立变更日志、冲突策略与提供商支持 |
| Wavelog | API v2 按远端 ID 拉取新增 QSO，按本地 revision 推送，持久化双向游标与去重状态 | 对实际 Wavelog 站点验证；同呼号多 profile 的位置分流仍需完善 |

## 离线分析

Web Q65 接收面板中的 OFFLINE DIGITAL WAV ANALYSIS 支持本地 48 kHz PCM16 WAV 文件、偏移、左右声道选择和五种数字模式。Q65 多时隙使用当前接收配置，可按相同时序奇偶性提取样本；分析与实时 RX 解码上下文隔离。浏览器测试验证样本提取和传输，打包后的媒体集成测试验证实际 Station DSP 解码。反向代理如限制大请求体，需要按 Q65 分析的实际样本量配置。

## Wavelog 配置

在 Station 进程环境设置：

- SKYROOF_WAVELOG_QSO_URL：完整 API v2 QSO URL，例如 https://your-wavelog.example/index.php/api/v2/qso
- SKYROOF_WAVELOG_TOKEN：有对应 QSO 读写权限的令牌，仅由站端保存
- SKYROOF_WAVELOG_PROFILE_ID：目标 station profile ID
- SKYROOF_WAVELOG_STATION_CALL：对应台站呼号
- SKYROOF_WAVELOG_SYNC_SECONDS：可选正整数秒数；未配置时仅通过桌面或 Web 手动同步，避免意外向外部账户写入。

自动和手动同步共享串行执行门，单轮有分页及结果统计。当前模式只交换新增通联，不宣称修改、删除或 QSL 状态双向镜像。配置与协议细节见 [原生客户端设计](remote-native-client.zh-CN.md)。

## 验收

以对应提交的 Compile Check、Remote Authenticated Host Station Device E2E、Remote Dockview Browser Interaction Smoke、Remote Media Service PCM16 IPC Integration、Remote V1 Multi-Process Development Package 和 aislop 结果为准。开发提交已触发这些检查不代表已经通过。未完成的模块不以替换原 MainForm 或移除旧功能作为迁移手段。
