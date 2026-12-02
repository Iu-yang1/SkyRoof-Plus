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

## 验证和剩余
- 新增协议模拟、跨 adapter VFO 恢复、原生 STOP/C2、Hamlib split、浏览器 SSTV 文件导入回归。未执行本地 .NET 构建；实际结果以统一 CI 为准。
- Standalone MainForm / LegacyStationRuntime 完整实现 IStationClient 仍未完成，原工作区不替换、不引入空实现。其他型号的 Hamlib 通用功能与型号专用扩展不是同一验收项。
- RC-3040S 校准为对照测量，不等于完整标定模型或硬件写入。原生依赖的上游源码版本和厂商许可仍须按实际文件确认。不得据此宣称所有 P1-P2 完成或发布正式版本。
