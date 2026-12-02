# Remote V1.7 集中开发批次

基线：66ee4d946ee40e39a9a108b0589374e3b265028d。暂存分支集中提交后再推进 PR #254，不按单模块等待 CI。所有新增 C# / React 功能仍须通过既有完整 CI。

## 新配置
- `SKYROOF_ROTATOR_DIALECT=rc3040s-lan`：使用 Device 所有者直接连接控制器 TCP/60020，管理通过已有原生 WebSocket/60030 实现；原 rotctld 默认路径不变。
- `SKYROOF_CAT_DIALECT=rigctld-split`：查询 Hamlib 的 split/VFO 状态，使用 I/i、X/x 访问独立 TX。普通 rigctld 仍保持原来的 simplex 行为。Hamlib RF gain 通过标准归一化 level 访问，不发送 Icom 专有 scope 指令。
- `SKYROOF_ICOM_SPLIT_RX_VFO`：保留 AUTO/A/B 设置。UDP 会话失效后的选择恢复由 Device worker 保留，恢复不重放音调写入；仅限同一 Device worker 生命周期，不宣称进程崩溃后可恢复。

## RC-3040S
Desktop 和 Web 通过同一个 DeviceRotator RPC 转发原生管理命令。管理前停止跟踪及运动，速度写入前重新核对身份、写后读取配置并核对 C2。未确认管理写入或重启时，需要读回控制器状态再恢复 Point；STOP 不受影响。校准入口计算独立轴角减 C2 的差值，不发送未经确认的固件零点/EEPROM 写入。

## SSTV
跨客户端文件为 `.sstv.json`，schema=1，支持图片 base64、8 层文字、百分比坐标、尺寸、RGB、模式、样式及独立 ID 呼号/CW/FSK 选项。导入只修改编辑器，不触发发射；各自图库保留本地存储方式。该互操作是显式文件导入导出，不是在线同步服务。

## 依赖
runtime/inventory.json schema=2 增加实际分发二进制路径、长度、SHA-256 与仓库 Vendor 文件精确匹配。没有匹配的条目需要核对构建或运行时来源；匹配不等于取得再分发权。SDRplay API DLL 标记需核对对应版本的厂商条款，不擅自声明授权。

## 第二轮收敛

- **Standalone (unified local IPC)**：在启动设置选择新模式，使用本地可写的 Supervisor JSON（用部署脚本 `New-StationConfiguration.ps1` 在用户数据目录生成，不使用 `-ProtectState`；配置中的 Station ID/pipe 必须和启动 profile 一致）。桌面从 Device 工作目录推导对应版本 Supervisor，启动 foreground 进程组，不启动 Host、不要求注册 Windows 服务、不连接 WAN。关闭桌面或父进程退出时走已有 Supervisor 清理流程（释放本机 PTT、STOP 及停止子进程）；配置文件所有权锁避免同一配置被新旧启动模式同时运行。启动前应停止旧版本服务及其他硬件控制者。原 MainForm 仍作为 Legacy Standalone 保留，不宣称已逐控件迁移，也不自动转换旧配置；依赖 Host 的 Web/摄像头等功能使用 Server Workspace。
- **RC-3040S**：将校准测得的 `独立角度 - 原始 C2` 保存到 Station 硬件配置 `SKYROOF_ROTATOR_AZ_OFFSET_DEG` 和 `SKYROOF_ROTATOR_EL_OFFSET_DEG`，重启 Device 后生效。正向反馈和反向 POINT 采用同一校准模型；PARK 和路径优化使用修正后的机械坐标，且与固件可达范围相交。整数角度命令量化不得越过行程，默认偏差 0。不声称完成固件 EEPROM 写入、非线性误差或实际轴角验证。
- **Hamlib**：`HAMLIB_LEVEL:READABLE/WRITABLE`、`HAMLIB_FUNC:READABLE/WRITABLE`、`HAMLIB_PARM:READABLE/WRITABLE` 读取驱动声明的能力集合；用 `HAMLIB_LEVEL:RFPOWER`、`HAMLIB_FUNC:NB` 或其他驱动支持的 token 读写和回读。数值采用 Hamlib 单位，功率不是直接瓦数，具体设备支持取决于驱动。没有虚构各型号专有原始 CAT 指令。
- **SPLIT CTCSS**：保留同一 Device worker 内的 UDP 重连恢复和原 RX VFO 读回。设备进程崩溃后的恢复不在本次实现中。
- **原生依赖**：用户明确取消独立的第三方再分发许可人工核查门槛；继续随包保留来源、哈希、许可证/NOTICE 和未核实标记，不宣称取得厂商授权。
- **发布**：按用户最新授权将统一程序集版本更新为 `2.0.0`，使用 master 的正式 `v.2.0.0` 发布请求及完整构建、浏览器、Device CAT 回归、aislop 质量门禁；新增对本轮两个明确被替代分支的祖先校验及带 SHA lease 的删除，仅在 master 正式发布资产全部校验通过后执行。其余开发分支不动。

## 验证

新增校准模型、量化边界、Hamlib 参数能力/实际读回、Standalone profile 和 foreground 生命周期模拟；保留旧协议与 UI 测试。构建、aislop、安装与发布状态必须以本轮最终提交实际 CI 为准；不以旧提交结果替代。实机、长时运行和公网条件另行注明。

## 2.0.0 发布修复

- 基线 `df008f6` 的 aislop 0.18.1 为 91/100，1,444 个文件，新增 1 项异常捕获错误；改为明确记录父进程退出和取消事件，不修改基线。
- 同基线的 Device 集成测试在 RC-3040S 的 CR-only 帧上超时；独立 CR/LF 解析器在接收 CR 时立即完成帧，模拟器也按 CR 读取，回复改为 CR-only，以验证 STOP 抢占 C2 后不会等待额外 LF。
- `Directory.Build.props` 为版本唯一来源，更新桌面与 Station 安装器的版本传递及测试项目锁文件；集成发布流水线负责 `v.2.0.0`，旧单安装器流水线在 2.0.0 时不创建重复 Release。所有安装包、SHA-256 与发布状态以最终 CI 实际结果为准。
