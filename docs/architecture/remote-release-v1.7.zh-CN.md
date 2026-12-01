# SkyRoof Remote V1.7 发布候选流程

Remote V1.7 独立采用 `remote-v1.7-rc.N` 标签，不改变 SkyRoof 主程序的现有版本号，也不覆盖 Latest Release。

## 统一桌面客户端发布契约

- 唯一桌面项目为 `SkyRoof/SkyRoof.csproj`，唯一 apphost 为 `SkyRoof.exe`，唯一桌面安装器为 `SkyRoofSetup.exe`（`install/SkyRoof.iss`）。不为 Remote 单独 fork 客户端、创建另一套版本号或维护另一份安装器。
- 默认 Standalone：无 RemoteStation.json 时直接进入原 MainForm，不要求 Station、Host、令牌或网络连接。保留主分支全部功能、设备驱动、原设置和日志。
- ServerWorkspace 与 RemoteClient 使用同一个 StationIpcForm 和 IStationClient；分别使用 Named Pipe 与 HTTPS/HTTP2 gRPC，均不初始化本机独立 CAT/SDR。
- 切换模式保存配置并正常重启，只有兼容性入口 `--remote-station <pipe>` 可临时覆盖启动模式，不写入设置；复用统一初始化与关闭流程，保留旧显式 IPC 入口允许多个工作台的行为。
- 集成 ZIP 中的客户端必须与同次构建上传的 SkyRoofSetup.exe 字节一致；服务端仍是可选独立安装器。Preview ZIP 是 CI 诊断产物，不是第二个客户端发行版。
- Standalone 回归和 Remote 功能迁移分别验收；缺少 Remote 等价功能不能成为删除原 MainForm 功能的理由。

## 验收与发布

1. PR #254 的当前提交必须通过 Windows Compile Check、端到端、Web 浏览器、媒体和打包检查、aislop。确认 [功能迁移验收矩阵](remote-mainform-parity.zh-CN.md) 中剩余项目与候选版本范围。
2. 合并后确认 master 的完整 SHA。打开 Remote V1 Multi-Process Development Package workflow，选择 master，填写新的 `release_tag`（例如 `remote-v1.7-rc.1`）和 `expected_sha`。两个输入均留空时仅构建测试产物。也可通过显式修改 `deploy/remote/rc-request.json` 发起一次性 RC 请求：仅 master 的 push 且该文件相对 push 前版本发生变化时生效，绑定此次不可变的 GitHub SHA。普通 push、PR 和未修改请求的后续提交不会发布。两种入口使用同一资产、质量、浏览器和版本校验。
3. 发布 job 依赖集成安装包、独立质量门与浏览器检查。核对同一次运行中两份安装器和原始服务端 ZIP 的内容与 revision；生成 SHA256SUMS.txt。
4. 创建私有 draft，上传全部资产，逐个核对 GitHub API 返回的资产长度及 SHA-256，再将 draft 转为 prerelease。失败时保留 draft 供检查，不覆盖既有标签或已发布版本。

## 产物

| 文件 | 用途 |
| --- | --- |
| SkyRoofSetup.exe | 独立桌面/原生远控客户端 |
| SkyRoof-Remote-Station-Setup.exe | Windows 台站六进程服务与内置 Web |
| SkyRoof-Remote-V1.7-Integrated-win-x64.zip | 台站机集成安装（包含两份 EXE、说明及校验清单） |
| SkyRoof-Remote-V1-development-win-x64.zip | 原始服务端部署包 |
| SHA256SUMS.txt | 发布文件完整性校验 |

安装器目前未做 Authenticode 签名。真实设备、射频、机械旋转器的实机验证单独记录。经用户确认，本次不要求长时间运行或公网弱网专项验收；保留构建及短时功能回归。此流程只发布 RC，不等同全部原 MainForm 功能已经迁移。

## 回滚

停止当前 Station 服务，使用部署包内的版本切换/回滚脚本恢复上一已知可用版本及对应配置。升级前备份 SQLite、配置、target-groups.pb 和 tracking job；不要用较旧数据库覆盖仍需保留的通联记录。失败的 draft 经检查后可清理并使用新 RC 标签重新发布。

## 历史开发分支清理

在完整的 SkyRoof Git 工作区运行 `py scripts/prune-merged-branches.py` 生成清单，`py scripts/prune-merged-branches.py --apply` 才删除远端分支。需要已认证的 GitHub CLI 和 Git push 权限。仅清理 tip 已被默认分支包含、无开放 PR、非保护分支且未被默认分支或活动 PR 工作流直接引用的分支；保留默认分支与 gh-pages，使用实际 tip SHA 的 force-with-lease 删除，拒绝删除审计后已更新的 ref。已 squash 或 cherry-pick 但原提交不可达的分支不自动删除。此工具不移动 tag，不改写历史，也不删除当前 Remote PR 分支。
