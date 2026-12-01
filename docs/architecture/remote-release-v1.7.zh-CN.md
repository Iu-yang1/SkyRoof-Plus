# SkyRoof Remote V1.7 发布候选流程

Remote V1.7 独立采用 `remote-v1.7-rc.N` 标签，不改变 SkyRoof 主程序的现有版本号，也不覆盖 Latest Release。

## 验收与发布

1. PR #254 的当前提交必须通过 Windows Compile Check、端到端、Web 浏览器、媒体和打包检查、aislop。确认 [功能迁移验收矩阵](remote-mainform-parity.zh-CN.md) 中剩余项目与候选版本范围。
2. 合并后确认 master 的完整 SHA。打开 Remote V1 Multi-Process Development Package workflow，选择 master，填写新的 `release_tag`（例如 `remote-v1.7-rc.1`）和 `expected_sha`。两个输入均留空时仅构建测试产物。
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

安装器目前未做 Authenticode 签名。真实设备、射频、机械旋转器与公网连接需操作员实机验收。此流程只发布 RC，不等同全部原 MainForm 功能已经迁移。

## 回滚

停止当前 Station 服务，使用部署包内的版本切换/回滚脚本恢复上一已知可用版本及对应配置。升级前备份 SQLite、配置、target-groups.pb 和 tracking job；不要用较旧数据库覆盖仍需保留的通联记录。失败的 draft 经检查后可清理并使用新 RC 标签重新发布。
