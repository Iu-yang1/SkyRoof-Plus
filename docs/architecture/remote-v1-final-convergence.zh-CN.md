# Remote V1.7 最终收敛与验收边界

## 架构约定

保留唯一 SkyRoof.exe、原 Standalone 主窗口和服务端/远端共用的 StationIpcForm。Standalone 原生运行态由 StationRuntimeState、LegacyStationRuntime 与展示绑定组织；StationIpcClient 的完整 gRPC 契约仍仅用于本地 IPC 与远程 WAN。原硬件功能不因远控迁移删除。不同呈现或运行时不能冒充已经全部统一。

## 本轮收敛

| 项目 | 实现 | 验收 |
| --- | --- | --- |
| 硬件配置 | 管理员批量编辑、版本校验、原子提交；Desktop 与 Web 复用校验 | Host HTTP 原子回滚与并发版本测试；服务重启读回 |
| 数据保留 | 三个 opt-in 天数配置；启动时清理已完成归档、磁盘容量诊断 | Foundation 模拟测试；检查正在录制、未完成任务与未知文件保留 |
| PARK | rc3040s-settled 策略复用旧稳定驻留序列及 STOP 后读回 | Device TCP 模拟；不宣称机械制动实测 |
| 路径优化 | Station 自动跟踪可复用原 PathOptimizer，基于未来轨迹与实际位置；手动 POINT 不变 | Device TCP 回归跨零度等价角度；预定位 STOP 竞争检查 |
| 多台站 | 本地命名档案保存、加载；SAVE 单独写入启动设置；不保存令牌 | 档案隔离与启动模式单元测试 |
| SSTV | Web 图片编辑（八层字幕、CW/FSK ID）复用 DSP 原生 43 模式编码，也支持上传 48 kHz mono PCM16 WAV，Station 封存与 Device 发射事务；接收图像继续走 Telemetry | Host 匿名/格式拒绝测试，完整设备链路待验证 |
| 分发 | 六进程包复制仓库许可证与现有第三方声明清单，纳入 manifest | 完整打包、安装升级与 SHA256；另核对所有新增二进制和 Web 依赖的许可 |
 
### 配置

- SKYROOF_RECORDING_RETENTION_DAYS（Station），SKYROOF_AUTO_QSO_RETENTION_DAYS（Station），SKYROOF_TELEMETRY_RETENTION_DAYS（Dsp）：0 或未设置时保留全部；正整数表示服务启动时的保留期限。SQLite 主库不自动清理。未完成及不可识别的归档保留。当前不是持续容量配额管理。
- SKYROOF_ROTATOR_PARK_PROFILE（Device）：默认沿用普通 rotctld；rc3040s-settled 使用到位驻留和 STOP 后读回。设备控制仍经 rotctld，不替代 RC-3040S 原生网络管理、标定或全部运动规划。
- SKYROOF_ROTATOR_OPTIMIZE_PATH（Station）：true 时自动跟踪利用共享路径优化算法；默认关闭。手动机械角度与 PARK 路径仍按原语义。
- Web 硬件设置可逐项编辑或批量提交；配置文件保存不等同运行态即时变更。使用原服务管理方式重启并核对实际读回。
- 原生 Remote / Server Settings 的 LOAD PROFILE 只填充编辑器，SAVE PROFILE 只保存命名档案，SAVE 才写入启动设置。
- Web VIEW → SSTV：上传已编码的单声道 WAV，最大 540 秒，使用站端实际 TX 频率及模式。取消请求后应核对 CAT RX 读回；浏览器不独立打开 CAT。图片编码已通过 Station DSP 共享原生编码器；图库、模板与手动 AFC 等仍由桌面提供。

## 发布前尚需核对

原 MainForm 独立运行时与完整 IStationClient 尚未彻底对等；其他型号特有 CAT 命令、原生 RC-3040S 管理和 Web SSTV 图库/模板、手动 AFC 仍有差异。保留原有实现并明确记录，不把差异写成已完成。长时间运行和公网弱网专项不属于本次既定门槛；真实设备、相机、外部账号与 Authenticode 签名仍须如实标注。

以最终提交同一 SHA 的全部既定 CI、aislop、完整包及升级验证为准。通过后按 [RC 发布流程](remote-release-v1.7.zh-CN.md) 合并 master、使用 expected_sha 构建新标签并验证发布资产，不覆盖已有发布。CI 排队、旧 SHA 通过、开发 ZIP 或草稿均不代表新 RC 已发布。

## FM CTCSS

Native 与 Web 共享 38 个标准音调、显式 OFF 和站端 FM 发射前重新应用。`SKYROOF_TX_CTCSS_TENTHS` 为可选持久启动策略（670 表示 67.0 Hz，0 表示 OFF，未设置则不管理）。Native Icom LAN 在已支持的工作路径上执行 CI-V 并校验读回；SkyCAT 当前仅能确认命令 ACK，不能冒充硬件读回。非 SAT 的原生 SPLIT 音调寻址尚未实现。实际电台验收与模拟测试分别记录。

## 依赖声明

Windows 打包在 manifest 生成前依据实际 publish 目录的 `.deps.json` 与 npm 生产依赖 lock 生成 `licenses/runtime/inventory.json`，复制可获取的 NuGet/npm 上游许可证与 NOTICE。未声明或未取得的许可不能由自动清单推断；原生运行库与额外复制的二进制仍按已有手工声明清单和上游来源核查。
