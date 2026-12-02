# SkyRoof Plus 2.0.0 集成安装包

本包由同一个 GitHub Actions 工作流、同一 Git revision 的已通过测试的桌面安装器和 Station 安装器组成。manifest.json 记录 SHA-256；这不是 Authenticode 签名或实机验收证明。

## 选择安装方式

所有模式使用同一个 client/SkyRoofSetup.exe，标准模式无需安装服务端。默认 Standalone 直接使用原 MainForm；已有用户按原方式升级即可。通过 SkyRoof Remote Settings 保存运行模式，重启后生效。

- 独立服务端：运行 server/SkyRoof-Remote-Station-Setup.exe，包含六进程服务和 Host 内置 Web。
- 台站机集成版：先安装服务端，再运行 client/SkyRoofSetup.exe；使用开始菜单 **SkyRoof Remote Settings**，不需要先启动本地 CAT/SDR。
- 远控模式：只安装 client/SkyRoofSetup.exe，使用同一设置入口选择 Remote client (HTTPS / HTTP2)。

需要 Windows x64、.NET 10 Desktop Runtime（桌面）、.NET 10 Runtime / ASP.NET Core 10 Runtime 和 PowerShell 7（服务端）。安装器只注册尚未配置的服务，不自动启动真实电台。

## 台站机首次配置

1. 从开始菜单打开 SkyRoof Remote Settings，选择 Server workspace，Station ID 为 alpha、IPC pipe 为 skyroof-alpha-station、Web origin 为 http://127.0.0.1:8076。
2. 以管理员身份运行设置入口，打开已安装的 Supervisor JSON。配置 Device 的实际设备地址及凭据、CAT 后端和旋转器；Host 设置 SKYROOF_BOOTSTRAP_ADMIN_USER 和 SKYROOF_BOOTSTRAP_ADMIN_PASSWORD（至少 12 字符）。如果安装使用了另一管理员账户，显式执行 AUTHORIZE THIS WINDOWS USER 或配置实际操作员 SID。不得授权 Everyone。
3. 保存配置、保存桌面启动模式，再启动 SkyRoofRemote-alpha 服务。使用 TEST CONNECTION 检查 IPC；访问 http://127.0.0.1:8076/health/ready 检查设备读回。Web 登录地址为 http://127.0.0.1:8076/。
4. 重新打开 SkyRoof，即可进入本机 Station IPC 工作台。不得同时开启 Standalone 的设备连接与占用相同硬件的 Station。

## 公网原生客户端与 Web

安装器默认注册两个仅绑定回环的 Host 监听端口：8076 HTTP/1 Web 与 8077 HTTP/2 gRPC。按 configuration-examples 中的 FRP/Caddy/Nginx 示例接入 HTTPS，原生 RPC 路径转发到 HTTP/2，其他 HTTP/WSS 请求转发到 Web。不要直接对公网开放 h2c。

浏览器登录后创建 Station access token；远程电脑设置 Remote client 和对应 Station ID、HTTPS Origin，保存后重新打开 SkyRoof，输入令牌。测试本机原生 gRPC 时可使用 http://127.0.0.1:8077；Web origin 留空将自动使用 8076，也可显式指定自定义 Web origin。公网 HTTPS 共用 origin 时无需填写 Web origin。配置编辑器支持修改 Host 的 Kestrel__Endpoints__*。令牌不写入桌面配置文件。

升级前备份站端 SQLite 与配置，使用版本切换脚本，不覆盖正在运行的服务目录。卸载服务保留台站状态。2.0.0 保留 Legacy Standalone 与统一本地 IPC 模式；不声明公网、射频、机械实机或全部旧 MainForm 功能已经验收。

### Windows 远程客户端令牌

登录目标台站 Web 工作台，在标题栏点击 `DESKTOP ACCESS`，输入名称并创建令牌。将一次性显示的令牌复制到 Windows Remote Client 登录界面。令牌有效期 30 天；可以在同一面板撤销，撤销后客户端的后续认证请求将被拒绝。令牌原文不会出现在查询列表中。

### 外部日志（Wavelog）

在 Station 进程配置 `SKYROOF_WAVELOG_QSO_URL`、`SKYROOF_WAVELOG_TOKEN`、`SKYROOF_WAVELOG_PROFILE_ID` 和 `SKYROOF_WAVELOG_STATION_CALL`。例如 URL 为 `https://your-wavelog.example/index.php/api/v2/qso`，令牌具有 qso:read 和 qso:write 权限。重启服务后，在桌面 QSO LOG 或 Web 日志面板点击 SYNC WAVELOG；如果提示还有待同步记录，继续执行。支持双向新增记录、增量游标恢复及历史对账。启用 SKYROOF_WAVELOG_RECONCILE=1 和同步周期后可自动合并非冲突的历史字段；冲突和删除需显式处理。请先在测试 station location 验证，不要将不同位置的同呼号日志混入同一个 profile。

### QRZ Logbook 与卫星组

在 Station 环境配置 `SKYROOF_QRZ_LOGBOOK_KEY`、`SKYROOF_QRZ_BOOK_ID`、`SKYROOF_QRZ_STATION_CALL`，需要限定位置时设置 `SKYROOF_QRZ_STATION_GRID`。在日志面板点击 SYNC QRZ。仅同步新增通联，遇到服务端拒绝时保留游标，不覆盖远端记录。先用测试日志本验收。

在 TRACKING/SATELLITE GROUPS（Web）或 SCHEDULE（桌面）创建目标组并保存到 Station；设置最低峰值仰角和优先级后预测过境，生成待执行队列。站端组文件位于 `target-groups.pb`，升级、迁移时应与 tracking job、SQLite、配置一同备份。
