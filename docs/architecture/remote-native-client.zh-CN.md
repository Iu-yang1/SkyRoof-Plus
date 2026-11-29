# 原生 Windows WAN 客户端（开发中）

原桌面 StationIpcForm 复用 IStationClient 的 50 个操作；Local IPC 仍使用 Named Pipe，RemoteClient 使用 Host HTTPS/HTTP2 的 protobuf 服务。Standalone MainForm 不变，尚未迁移到统一接口。

## Host 配置
现有 Host HTTP1 和原生 gRPC h2c 使用不同的本机监听端口，避免明文 HTTP1/HTTP2 ALPN 歧义。在 Supervisor 配置的 Host 环境变量添加：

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

当前未验收真实公网、TLS 反代、弱网音频抖动或实机。Station 独立 AUTO QSO、MainForm 全面迁移仍为后续任务。现有 HTTP/SignalR/WebRTC 接口不变。不能把本地模拟测试等同于公网测试。
