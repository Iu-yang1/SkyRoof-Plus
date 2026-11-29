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
