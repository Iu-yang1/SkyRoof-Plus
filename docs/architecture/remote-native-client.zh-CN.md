# 原生 Windows WAN 客户端（开发中）

原桌面 StationIpcForm 复用 IStationClient 的 50 个操作；Local IPC 仍使用 Named Pipe，RemoteClient 使用 Host HTTPS/HTTP2 的 protobuf 服务。Standalone MainForm 不变，尚未迁移到统一接口。

## Host 配置
现有 Host HTTP1 和原生 gRPC h2c 使用不同的本机监听端口，避免明文 HTTP1/HTTP2 ALPN 歧义。新安装可传 `-NativeGrpcPort 8077`，默认仍为 0（仅现有 Web）。已安装站点可在 Supervisor 配置的 Host 环境变量添加：

```json
{
  "Kestrel__Endpoints__Web__Url": "http://127.0.0.1:8076",
  "Kestrel__Endpoints__Web__Protocols": "Http1",
  "Kestrel__Endpoints__Native__Url": "http://127.0.0.1:8077",
  "Kestrel__Endpoints__Native__Protocols": "Http2"
}
```

将原有 8076→18076 的 FRP TCP 代理复制一份为 8077→18077（VPS 仅回环访问）。由 Caddy / Nginx 的 HTTPS 终结代理根据 protobuf service path 转发至 h2c 或旧 Web 服务。示例见 deploy/remote。禁止将未加密的 8077 暴露到公网；Windows 客户端只允许 HTTPS 或本机 loopback HTTP。

客户端设置 RemoteClient，填实际站点 ID 和 HTTPS Origin，重启输入服务器生成的访问令牌（只在内存）。本机硬件不初始化，CAT/旋转器/PTT/CW/DSP/跟踪/日志/录音使用同一面板与同一 Station 核心。Viewer 只读；Operator/Administrator 允许控制。每次请求重新鉴权，长 RPC 重新检查令牌、角色。手动发射身份由 Host 使用用户、凭据和客户端实例 ID 派生，不能由请求中的 session_id 冒充；断线由 Device 心跳租约释放。

当前未验收真实公网、TLS 反代、弱网音频抖动或实机。Station 独立 AUTO QSO 已接入代码但新提交 CI 尚待验收；MainForm 全面迁移仍为后续任务。现有 HTTP/SignalR/WebRTC 接口不变。不能把本地模拟测试等同于公网测试。

## 独立自动通联任务

旧 Web/HTTP NDJSON FT4/Q65 路径仍默认随连接停止，但现在只是 Station 的 Start / Events / Renew / Stop 转发；6 秒未续租取消。Windows AUTO QSO 面板增加 START DETACHED JOB / RECONNECT / STOP STATION JOB，显式开启独立任务。断开客户端后可以使用 Job ID 重新读取连续事件，取消观察不等于停止任务。Station 独立执行原有 FT4/Q65 协议序列，保留原波形、时隙和实际 TX 回执验证，持久化事件与终态。Station 崩溃或重启标记 interrupted，绝不自动重发未确认的波形。WAN 独立任务绑定授权用户及令牌期限；Host 可用时检查撤销及角色变化，本机受信 Named Pipe 任务不依赖 Host。Host 不可用期间撤销不能即时传到 Station，此时已授权的独立任务仍受令牌有效期与用户设定的尝试次数约束。


## 2026-11-29 P0–P2 增量实施与验收

本节覆盖续开发提交；不把早期 CI 结果视为最新 HEAD 的通过证明。

| 提交 | 实施与边界 |
|---|---|
| 917fa1e | 统一 IStationClient 麦克风适配，异步连接验证，定时 PCM 单调时钟末段等待，DSP 启动诊断；Compile Check、Media、DSP、Station E2E、aislop 已成功 |
| e624952 | Station Logbook SQLite WAL/FULL 事务存储，旧 JSON 单事务迁移保留原文件，数据库 ID + revision 增量同步；Station E2E 已成功 |
| cd0e22f | Q65 多周期独立离线解码，双向 gRPC 流、同奇偶周期选择、共享 native averaging context；DSP Integration 已成功 |
| bb10395 / ec4c826 | Icom CI-V DUP± 100 Hz 偏移读写、Dualwatch 状态与控制、手动编辑与定时 TX owner 协调；最终集成验收待 CI |
| a4b0964 | SignalBus 批量读保持 SBS1 共享内存格式，包含 epoch、覆盖、丢帧断言；不是无锁协议 V2 |
| 431bf88 | Supervisor 每秒原子更新无凭据的进程状态；Station Diagnose RPC 另执行 Device CAT、DSP、Media 查询；新增真实子进程崩溃恢复断言 |
| eb1f156 | Web Station Data 面板、认证 diagnostics 与 logbook/sync API、RX/TX Mode、Dualwatch；桌面诊断和安装器入口 |
| 1c112a2 | 浏览器 PCM 自适应 60–200 ms 预缓冲、溢出计数、RTC 暂时断线恢复窗口；Node worklet 测试进入构建 |

### 新配置与兼容

- 新建 Station 配置自动设置 Supervisor DiagnosticsFile 和 Station 环境变量 SKYROOF_SUPERVISOR_DIAGNOSTICS；旧站点需手工配置同一 JSON 文件路径。超过 5 秒的快照显示 stale；进程 running 不能代替 IPC 可达性。
- 日志自动创建 SQLite 数据库；迁移失败时事务回滚，原 JSON 保留。旧版回滚前必须导出 SQLite 新增 QSO，不能把原 JSON 当作最新备份。
- GET /api/v1/station/diagnostics 和 GET /api/v1/station/logbook/sync?afterRevision=0&limit=100 需要身份认证。后续分页使用响应的 databaseId、nextRevision。数据库身份变更需要重新全量同步；当前 Web 面板为会话内增量读取，并非外部日志服务双向同步。
- 原生 FT4/Q65 与 WSJT-X 外部音频/CAT Bridge 继续保留。FT8/MSK144/WSPR 独立 native codec、实时 slot receiver、自动任务状态机尚未完成；不将外部 WSJT-X 音频桥称为站端原生解码。
- 完整旧 MainForm 面板迁移、Web 全功能等价、无锁 SignalBus V2、真实弱网/公网 ICE 与 FRP、实际 RF 标定、物理 IC-9700 模式/双接收实测、安装升级/回滚端到端验证仍是剩余交付项。

当前保持 Draft PR，不创建正式 Release；最新累计提交的完整 CI 和 aislop 成功前不宣称完成全部 P0–P2。

## 2026-11-29 第二轮 P0–P2 续开发

- 基线 a3a1b8b 的 25 项工作流中 24 项通过，仅 aislop 未通过；c11a8fd 修正五项新增告警，aislop 已通过。该修复的 Compile Check 曾有 rotator continuous move 单项超时（1879/1880），已触发原样复测，不修改 STOP 行为。
- e68d055 新增 FT8/MSK144/WSPR 固定 mfsk ABI 原生波形与离线解码；Native ABI 46244426728、DSP 46244426751、Station E2E 46244426729 和 aislop 46244426710 已通过。
- e12c5c9 与 01eae1e 增加站端实时接收、桌面与 Web 控制、UTC 定时 TX。FT8/WSPR 采用完整 UTC slot，MSK144 采用独立流式 receiver；FT8 尚无提前解码驱动的自动 QSO，WSPR 尚无持续信标计划。672fbe7 增加三模式跨进程 SignalBus 回归，不将生成波形回放视为实际射频验收。
- 9333d80 增加桌面 SQLite 日志备份，以 Station database ID 区分文件，记录与 revision 在同一事务中更新，断线可续传，并支持离线分页查询。保存、导入和 ADIF 导出仍操作在线 Station；没有实现双向合并或离线编辑。新增 E2E 回滚和续传断言，验收以最新 CI 为准。
- 修复新 Host GET 路由 ASP0016（显式绑定 Delegate）；打开已有日志备份不执行 schema 初始化。旧配置若多站共用主机，应为每站指定独立 SKYROOF_NATIVE_DIGITAL_RESULTS_BUS；新配置自动生成各站名称。

剩余：旧 MainForm 全面迁移、Web 与桌面等价、SignalBus 无锁 V2 及实测吞吐、FT8/MSK144 自动 QSO 与 WSPR 信标计划、外部日志系统增量双向同步、完整公网/实机及最新累计 CI 验收。保持 Draft，不发布正式版本。


## 2026-11-29 第三轮 P0–P2

- P0: 原 4d51281 的 23/25 工作流通过，两项因新增 SQLite NuGet lock 未更新失败。af7f4be 恢复完整子模块 locked restore；CW Pileup benchmark 已通过（46254232549），Windows DSP 单元测试 1880/1880（46254469792）。安装器后续发现 e_sqlite3.dll 漏打包，ea9b51f 改为完整 win-x64 native DLL 复制，保留原安装载荷断言，最终 CI 待确认。
- P2: FT8 141696 x 4 PCM 样点（11.808 s）checkpoint A 和最终完整 slot 使用同一 native decoder；ABI 测试 46254232693 已通过。FT8/MSK144 自动交换和 WSPR 定次数、120 s slot 间隔任务接入 Station owner/lease/journal。桌面支持 detached，Web 当前 attached。MSK144 仍须验证真实 ping 的边界归属与完整自动交换消息；未实机发射。
- SBS2: 环形总线独立名称 _v2，64 位对齐、序列与 epoch 双检验、读者无 mutex，生产者保留写事务锁。默认 SBS1；统一各进程 SKYROOF_SIGNALBUS_PROTOCOL=2 可切换。Windows CI 46254931713 记录 50,000 x 4096 B 双读者：SBS1 65.2 MB/s、两读者均零丢帧；SBS2 1019.9 MB/s、读者分别丢 47144/43160 帧，均无撕裂且 loss accounting 正确。15.6x 是写入吞吐而非无损端到端带宽。新增 16 MB/s paced 测试，结果待 CI。
- P1: HTTP Station API 复用现有 gRPC recorder、AFC、orbit、logbook；Web Dockview 新增 Recorder/AFC，Tracking 新增过境预测、共同月面窗口、sky path、经纬度轨迹；Station Data 新增 QSO 查询、录入、分页 ADIF 导出。录音支持流式下载，不支持 HTTP Range。旧 MainForm 全量统一、Web/桌面完整等价、外部日志双向合并仍未完成。最新累计 CI、实际公网/射频/机械联动与升级回滚未验收，保持 Draft。

## Web 独立数字任务

FT4/Q65/FT8/MSK144/WSPR 的现有自动面板增加 START DETACHED JOB，复用输入参数。显式输入当前台站的访问令牌后启动；令牌仅在页面内存中使用，启动后清空。Station 独立执行，关闭浏览器不会取消。Digital 工作台的 STATION JOBS 可按当前登录账户查找活动任务、按 Job ID 查询持久化事件和明确停止。所有接口检查实际 Operator/Administrator 权限与任务归属；无令牌的 Cookie 登录不能启动独立任务。Web 不直接持有发射租约，原 Station 授权期限、发射事务及重启中断规则不变。新测试覆盖实际 Host/Station HTTP 启动与跨客户端查询、停止和权限；最新 CI 尚待验收。

## 外部日志增量同步（Wavelog API v2）

Station SQLite 是本站追加式日志主库，Web 与原生客户端通过同一 RPC 执行同步。配置 Station 的 `SKYROOF_WAVELOG_QSO_URL`（完整 HTTPS API v2 QSO 地址）、`SKYROOF_WAVELOG_TOKEN`（qso:read、qso:write）、`SKYROOF_WAVELOG_PROFILE_ID`、`SKYROOF_WAVELOG_STATION_CALL`，重新启动服务。登录凭据仅存在于站端配置，不发送给浏览器。点击 SYNC WAVELOG 后先按远端 since_id 拉取 ADIF，再按本站 SQLite revision 推送。每次最多拉取 100 条、推送 20 条；hasMore 表示还有待同步记录，重复执行直至完成。游标与入库/送达记录同 SQLite 事务提交，失败后从上次确认的位置继续。已从远端拉入的记录不会回传；同一 UTC 秒、台站呼号、DX 呼号、波段、模式/子模式、卫星的匹配保留本站原记录。不同记录同 ID 或匹配歧义停止并报告，不覆盖历史记录。只上传所配置呼号的记录；多个 Wavelog station location 共用同一呼号时须先选择与本日志实际对应的 profile，目前没有按 MY_GRIDSQUARE 分流。当前为新增 QSO 双向增量，不同步历史修改、删除、QSL 状态变更；Wavelog since_id 只提供新增记录游标。请求中断后依赖 Wavelog 的重复导入判定与本地游标恢复，尚未在真实用户 Wavelog 验证。

协议参考：https://docs.wavelog.org/developer/api-v2/qso/ 。Web ADIF 导入与桌面共用 StationAdif 解析器，站端原子提交；与原桌面备份同步相互独立。
