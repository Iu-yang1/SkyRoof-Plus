# Remote V1.7：MainForm 与 Web 功能迁移验收矩阵

本表区分已经实现的代码、仍然需要迁移的原功能以及验收要求；不能以 UI 可打开替代功能等价验收。

| 模块 | Remote 当前实现 | 尚需实现或验收 |
| --- | --- | --- |
| 主窗口布局 | 复用 DockPanel、UiSettings XML、稳定面板 ID、独立布局文件和缩放；原 MainForm 提供远控设置入口 | 独立模式设备启动、停止和媒体释放已迁入 LegacyStationRuntime；StationRuntimeState 与 UI Context 分离，CAT/PTT、自动选择、录音元数据、轨道预测、日志与媒体运行时通过绑定契约接入；原 UI 控件仍保留交互；桌面布局保存恢复需实际 Windows 验证 |
| 电台与频谱 | 远控工作台 CAT、频率/模式/PTT、音频、频谱和设备状态，Web 可重新打开面板 | 原生高性能 RF 绘制已复用；Web 与 Native 已提供 12 项 IC-9700 参数编辑、读回与角色校验，其他型号特有命令仍需逐项核对，真实硬件验收 |
| 卫星与旋转器 | 共享 Station 轨道跟踪、方位/仰角、手动控制与停泊；站端过境任务队列、优先级、完成当前过境、最高实时仰角与可调迟滞策略、自动录音、可选重启恢复；桌面和 Web 队列入口 | 站端卫星组已支持共享 CRUD、乐观并发编辑、批量过境预测、最低峰值仰角筛选及生成队列；原 Timeline 图形布局、最高仰角选择复用 Standalone 决策函数、站端实时轨道计算；预跟踪/预选及录音模式仍需逐项对照 |
| 数字模式 | 共享 Station 原生 FT4、FT8、Q65、MSK144、WSPR；独立任务；Web 离线 WAV 解码及 Q65 多时隙分析 | Native CW 支持 NewCW/DeepCW 选择与按关联 ID 对齐的实时通道快照；遥测字段、CRC、SNR/CFO、HEX 与媒体状态可读显示，保留原始 JSON；已接入原生遥测媒体历史浏览（使用已验证的 Host 会话）；实时渐进图像刷新已接入；Native SSTV 已接入 Station AF 流和原解码/图片 WAV 编码器，支持手动模式、AFC、图像预览与保存；原生图片发射使用封存 PCM 波形、Device 时钟启动和取消事务（Native Icom LAN TX 或站端 WASAPI）；原 SSTV 工作台已切换为共享实现；站端 WASAPI 使用显式设备配置；真实声卡与 CAT 组合仍需验收 |
| 摄像头与 SDR | Web 已有摄像头和 SDR 操作入口；Native STATION SDR 接入相同 StationSdr gRPC，可查询状态、设置中心/信道频率、采样率、可选增益及启停 | Native 摄像头支持发现、profile、快照轮询、相对 PTZ、独立 STOP；Native 已接入原 mpv/D3D11VA 播放器连续视频，完整设备配置及实机等价验收尚待完成 |
| 日志 | 共享 Station SQLite、ADIF 解析、事务导入、桌面旧 ADIF 目录迁移；Web 查询与 CAT 填充 | 已增加 SQLite 变更日志、墓碑、乐观并发编辑与双端编辑/QSL；旧 Logger DLL 无通用同步协议；历史对账支持手动分页及可选站端自动合并；冲突、删除与远端缺失需显式处理 |
| Wavelog | API v2 按远端 ID 拉取新增 QSO，按本地 revision 推送，持久化双向游标与去重状态 | 新增稳定 ID 绑定、三方合并、PATCH/DELETE、按呼号和网格区分 profile；实际站点、多 profile 与 QRZ 账户仍需验收 |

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
- SSTV 原生接收复用现有解码器，订阅 Station AF；图片编码及 WAV 导出复用原编码器。TX 使用 `start_when_ready` 扩展，在 Device 波形校验及封存后按站端时间启动，原定时 TX 语义不变。Native gRPC 容量统一为 64 MiB，新增 33 MiB 错误哈希端到端测试（应在 Device 校验拒绝且不触发 PTT），不等同于长时间实际射频发射验收。

- 调度任务在 Station 中执行，不依赖浏览器或桌面在线。UTC 时间窗由过境预测产生，队列按优先级选择，支持完成当前过境再切换。可选重启恢复只重新评估当前 UTC；不补发过去的操作。
- 日志编辑使用 expected/replacement 比较与事务提交；删除使用 tombstone，避免旧副本复活删除记录。旧 SQLite 数据迁移至变更日志，桌面备份和 Web 增量视图消费更新及删除。
- 多 profile 配置使用 SKYROOF_WAVELOG_PROFILES（JSON 数组，例如 [{"id":1,"call":"K1ABC","grid":"FN42"},{"id":2,"call":"K1ABC","grid":"FN31"}]），或沿用单 profile 环境变量并设置可选 SKYROOF_WAVELOG_STATION_GRID。匹配区间不得重叠；各 profile 独立游标。
- Wavelog reconciliation：选择本站 QSO ID、profile ID，远端 ID 可省略（需唯一匹配）。PREVIEW 只读，MERGE 使用已记录的共同基线判断单边修改与冲突；PREFER STATION/WAVELOG 显式解决差异。远端 404 不自动删除本站记录；已删除的本站 ID 可继续用于对账。远端 API 未暴露的字段保留；不伪造 LoTW/eQSL 确认。远端未提供原子 CAS，因此写后读回检查不等于跨系统事务。
- Provider 接口支持 Wavelog 与 QRZ；QRZ 通过 FETCH/INSERT 同步新增记录，不使用 REPLACE，不承诺历史修改/删除对账。旧 Logger DLL、TQSL 仍按各自协议使用，不计为等价同步后端。
- 测试新增 ScheduleChecks、LogbookMutationChecks、WavelogReconcileChecks；实际通过状态以对应 CI 为准。新增 TargetGroupChecks、QRZ fixture 和历史分页测试。完整原 MainForm 迁移、全部 CW/SSTV/遥测交互等价以及实机/真实外部日志账户验收尚未完成。

## 共享卫星组、外部同步与发布

- Station 保存卫星组数据；`SKYROOF_TARGET_GROUP_FILE` 可覆盖文件位置，现有安装默认沿用 tracking job 所在状态目录。Native 与 Web 共享 revision，修改冲突时重新加载。
- 设置 `SKYROOF_WAVELOG_RECONCILE=1` 且配置 `SKYROOF_WAVELOG_SYNC_SECONDS` 可启用历史扫描。批次预览与合并具有独立游标；只合并非冲突字段，不自动传播删除。
- QRZ 配置：`SKYROOF_QRZ_LOGBOOK_KEY`、`SKYROOF_QRZ_BOOK_ID`、`SKYROOF_QRZ_STATION_CALL`，可选 `SKYROOF_QRZ_STATION_GRID`。使用桌面/Web 的 SYNC QRZ，按 provider 独立保存游标。真实 API 权限、返回值及重复记录行为仍需账户验证。
- 发布候选流程见 [Remote V1.7 发布说明](remote-release-v1.7.zh-CN.md)。

## 原生遥测媒体历史

DIGITAL / TELEMETRY → TELEMETRY MEDIA HISTORY 使用 AUTO QSO 页已认证、已核对 Station 实例的 Host 会话。按 NORAD 和 UTC 日期分页读取站端归档，支持 JPEG/PNG 预览、WAV 播放、文本预览及原始字节保存。手动刷新或 Live images（3 秒轮询当前 UTC 日最新页）可获取新的渐进产品版本，保留所选产品，已打开图像只在版本变化时刷新；历史分页不被轮询抢占，音频不自动重播；不启动新的 DSP 或硬件、不复制站端存储。RemoteClient 使用本次登录凭据自动连接 profile 中的 Web Host，并核对实际 Station 实例；本地 ServerWorkspace 仍可显式连接 Host。原生 gRPC 端口不保证提供 HTTP 归档。本次新增测试待最新 CI 结果。

RemoteClient 的启动登录不再要求在 AUTO QSO 重复填写同一 token；Web Host 认证失败不会使已验证的 gRPC 工作台退出，仍可手动连接。凭据不写入 profile。不同 Web origin 仅使用已选配置，实际实例不匹配时不启用 HTTP 业务。

过境队列及卫星组支持 Off/AF/通道化 CF32 IQ 三种录音策略，沿用站端录音任务 ID 与 LOS 停止机制。旧 `record_audio` 字段保持兼容；`record_iq` 为增量字段，互斥校验避免同一任务歧义。E2E 验证选中 IQ 过境后启动正确录音类型并在停止调度后释放录音任务。

调度新增可独立启用的空闲期预选、60 秒 AOS 预定位（仅目标已启用旋转器跟踪时），与旧计划默认关闭的协议行为兼容。预选在刚开启调度时立即进行，过境结束后等待 30 秒；Device 在命令锁内遇到 TX 时延后预选，不改变正在发射的频率。预定位使用 AOS 预测方位仰角，STOP 在站端撤销本队列后续自动旋转；不提前启动录音。尚需模拟/实机验证机械动作及实际设备时序。

Native ONVIF 连续视频沿用 Standalone 的 mpv/D3D11VA 播放器；客户端经已认证的 Host HTTP 流读取 fMP4 并通过 stdin 传递媒体字节，RTSP 密码保留在站端、Bearer 不进入 mpv。保留快照/PTZ，选择 profile 或关闭工作台取消视频任务；需要客户端 mpv.exe 与可用 GPU 解码器，站端 FFmpeg 仅 remux。真实相机/GPU 连续播放仍需设备验证。

Native RF scope 使用 Standalone 的 `IcomLanSpectrumView`、有界处理线程和 OpenGL 瀑布/GDI 回退；SRF1 已归一化上下边界还原 center/span 或 fixed 边界，保留 MAIN/SUB、原始幅值和失锁状态。AF 仍走独立 dB 绘图。频谱点击调谐经 Station 事务，RIT 依赖当前卫星 RadioLink；实际 CAT 频率覆盖层不虚构 RF 校准或转频器偏移。Native 桌面 RADIO PARAMETERS 已接入 12 个类型化参数（含 scope 速度/跨度、参考电平、固定边界、RF gain），使用 Device 串行事务及读回验证；Web RADIO PARAMETERS（RADIO 及 RF SPECTRUM）已共享 Station 参数读写协议，Viewer 仅允许读回，Operator/Administrator 可写。

## SSTV 共享工作台与 Standalone 媒体生命周期

Native SSTV 入口使用原 `SstvConsolePanel`（43 模式、四页、图库、八层文字、模板、宏、离线 WAV、CW/FSK ID）。接收改由 Station AF 订阅；发射通过 `ISstvTransmitSession` 适配器上传已编码的 PCM，复用 Device 所有权事务。原 Standalone WASAPI/CAT 路径不变。共享 SQLite 保存明确确认的 QSO，保留图片文件名、SSTV 模式及 QTH 的 ADIF 扩展；图库/模板保存在客户端原数据目录，图片字节不自动同步到 Station。Station QSO 历史与导出按 SSTV 模式过滤，远端写入不产生第二份本地 JSONL 记录。实际硬件及长波形发射仍需验证。

Standalone SDR/Slicer 创建、释放、AF/IQ 路由、回放分发已从 MainForm 转至 `LegacyStationRuntime.Media`；窗体保留绘图、设备标签和配置入口。Context 保留 UI 窗口及 DockPanel 注册表，设备状态由独立 StationRuntimeState 持有；LegacyStationRuntime 不再持有 Context 或直接调用窗体。UI 绑定负责选择、显示及调度。原 Standalone 与 Remote 工作台仍有不同的呈现适配器，不能据此宣称所有窗体已合并。

## 本次 RC 验收范围

按用户确认，长时间连续运行与公网弱网专项测试不作为本次发布候选的门槛。保留现有短时功能、端到端、构建和质量检查，不删除相关测试或弱网恢复功能。

Station Device 可设置 `SKYROOF_TX_AUDIO_ENDPOINT` 为实际 Windows 发射声卡 endpoint ID，`SKYROOF_TX_AUDIO_GAIN` 为 0–1 线性增益（默认 0.35）。显式配置时，仅 start_when_ready 波形走本地 WASAPI，原有 UTC 定时数字模式继续使用 Native Icom LAN。声卡预初始化后才申请 PTT，取消、停止及接管使用同一 Device 所有权事务；真实声卡输出与电台输入路由由台站配置，模拟测试不代表实际射频验证。

## Standalone 运行态边界与 Web 参数入口

- `StationRuntimeState` 持有设备、配置及站端服务；`Context` 保留原有 UI accessors 以兼容面板，不复制设备或配置。`MainForm.RuntimeBindings` 提供明确的频率、选星、旋转器、媒体、日志与 UI 调度回调。录音事件使用值快照；应用关闭仍按原顺序释放 CAT/PTT、音频及录音。Audio/IF-AF/VAC/KISS 参数应用迁至运行时；SSTV 发射和遥测音频源不再保存 UI Context。
- `RadioParameterControls` 通过 SignalR `ReadRadioParameter` / `WriteRadioParameter` 调用现有 Device gRPC，不另开 CAT。每次读写重新核对会话及角色；固定边缘选择、离开工作区后过期回读和非法参数由界面及 Device 契约分别处理。
- 结构测试检查运行时、CAT、AutoSelector 与录音管理器不直接保存窗体/Context 引用，并验证无窗体的录音元数据；端到端测试通过 fake SkyCAT 核对增益、SUB span、非法值和 Viewer 拒绝写入。所有结论以当前提交 CI 为准。

## Web 持久化硬件配置与共享运行时

- MainForm 构造时先创建独立 StationRuntimeState，再注入 Context 和 LegacyStationRuntime；Context 不再是运行时所有权的唯一入口。旧面板访问器保留，未将不同呈现适配器冒充完全统一。
- Supervisor 将实际配置路径仅注入 Host。Web VIEW → Hardware Settings 通过管理员 API 读取及编辑当前台站设备参数，与 Windows 本地配置编辑器使用相同原子文件替换、版本冲突检测和硬件字段校验。密码只返回是否已配置，不返回原值；清除和替换均需显式提交。
- CAT、Icom LAN、rotctld、SDR、AFC IF、声道、SignalBus、TX 声卡及 ONVIF 参数保存至 supervisor.json；保存不会立即改变正在使用的设备。使用已有服务管理入口执行正常停止、重启后生效。Host 无受管配置文件时返回 503。未提供任意命令执行或修改进程可执行文件、IPC 授权的远程入口。
- 新增真实 Host HTTP、浏览器两台站隔离、文件版本冲突及启动运行时绑定回归。验证状态以实际提交的 CI 为准。

## 原生展示层边界与过境预测

- `PassRebuildCoordinator` 独立持有业余/分组过境计算任务、取消代数、两分钟缓存及已发布组身份；MainForm 仅提交选组快照和响应发布事件。保留同一组刷新期间旧快照、跨组清空以及位置/TLE 更新失效逻辑，后台计算不访问 WinForms 控件。
- `Context.Presentation` 使用 `DesktopPresentationBindings` 表达 18 个菜单状态、通用 Form owner、设备设置应用、状态更新及浮动窗口入口。原面板不再通过 Context 直接持有 MainForm；FT4 使用已有 FrequencyControl，不创建新的 CAT/PTT 所有者。实际 Standalone UI 与原布局、原设备流程保持兼容。
- Standalone 保留本地运行时和原生 MainForm；ServerWorkspace 与 RemoteClient 复用同一 StationIpcForm。此处不以删除旧 UI 功能实现表面统一。验收仍依赖对应提交的 Windows Compile Check、实际 IPC/Host 回归与完整打包产物。

统一客户端传输回归使用生产 `StationIpcClient`，在真实 Station/Device/Host 模拟进程间通过 IPC 与 HTTP/2 双向核对 CAT 调谐、旋转器指向/STOP、跟踪任务身份及共享日志。完整打包的 SCM 升级测试新增 Web 硬件配置保存、实际 Supervisor 文件读回和服务重启后的持久化断言；不将模拟读回当成真实机械/RF 验收。

## 2026-12-01 收敛增量

参阅 [最终收敛与验收边界](remote-v1-final-convergence.zh-CN.md)。该文档更新当前实现与尚待验证项，不将开发提交、模拟设备反馈或产物上传等同正式 RC 发布。
