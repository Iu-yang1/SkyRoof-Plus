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
- Web VIEW → SSTV：上传已编码的单声道 WAV，最大 540 秒，使用站端实际 TX 频率及模式。取消请求后应核对 CAT RX 读回；浏览器不独立打开 CAT。图片编码已通过 Station DSP 共享原生编码器。Web 图库与字幕模板通过浏览器 IndexedDB 持久化，不与 Desktop 或其他浏览器同步；Web AFC 可点击 IF 频谱选目标并明确提交中心与重新捕获。

## 发布前尚需核对

原 MainForm 独立运行时与完整 IStationClient 尚未彻底对等；其他型号特有 CAT 命令、原生 RC-3040S 管理、Web SSTV 完整桌面图库/模板互操作、客户端本地 WASAPI IF 采集等仍有差异。保留原有实现并明确记录，不把差异写成已完成。长时间运行和公网弱网专项不属于本次既定门槛；真实设备、相机、外部账号与 Authenticode 签名仍须如实标注。

以最终提交同一 SHA 的全部既定 CI、aislop、完整包及升级验证为准。通过后按 [RC 发布流程](remote-release-v1.7.zh-CN.md) 合并 master、使用 expected_sha 构建新标签并验证发布资产，不覆盖已有发布。CI 排队、旧 SHA 通过、开发 ZIP 或草稿均不代表新 RC 已发布。

## FM CTCSS

Native 与 Web 共享 38 个标准音调、显式 OFF 和站端 FM 发射前重新应用。`SKYROOF_TX_CTCSS_TENTHS` 为可选持久启动策略（670 表示 67.0 Hz，0 表示 OFF，未设置则不管理）。Native Icom LAN 在已支持的工作路径上执行 CI-V 并校验读回；SkyCAT 当前仅能确认命令 ACK，不能冒充硬件读回。非 SAT 的原生 SPLIT 音调现通过 25/26 的频率/模式对快照识别 A/B、选择 TX VFO、写入并读回 1B 00 / 16 42，最后恢复 RX VFO 并验证 SPLIT 状态与原频率/模式对。若两个 VFO 快照完全相同，可在 Device 硬件设置中显式配置 `SKYROOF_ICOM_SPLIT_RX_VFO=A` 或 `B`；AUTO 或未设置不猜测身份。事务仅在 RX 状态执行。异常时尝试恢复已知原 RX VFO；若网络失效、原身份尚未确认或恢复读回失败，则报错，不能声称恢复成功。跨会话自动恢复仍待完善。实际电台验收与模拟测试分别记录。

## 依赖声明

Windows 打包在 manifest 生成前依据实际 publish 目录的 `.deps.json` 与 npm 生产依赖 lock 生成 `licenses/runtime/inventory.json`，复制可获取的 NuGet/npm 上游许可证与 NOTICE。未声明或未取得的许可不能由自动清单推断；原生运行库与额外复制的二进制仍按已有手工声明清单和上游来源核查。

## 2026-12-02 P1/P2 增量验收

- 基线 `5095d6b` 的 pinned aislop [46792880586](https://github.com/Iu-yang1/SkyRoof-Plus/actions/runs/46792880586) 已成功，Windows Compile Check 成功；观察时整包尚未结束，不将旧 SHA 结果归给新提交。
- `7c6d6d2`：Web AFC 新增手动 IF 频谱选取、目标和中心频率范围校验、可选显式 Center 与 Gentle release；复用既有 Station Start/Retarget RPC，不创建新的 CAT 所有者。选择图谱或输入字段本身不会提交硬件操作。新增 authenticated browser fixture 验证提交 payload 与无隐式写入。
- `d16dce0`、`c51ffb5`、`763ec81`：Web SSTV 图库/模板使用 IndexedDB transaction completion，图片保存原始 File、模板保存八层文字与位置/大小/颜色、模式和 CW/FSK ID 设置。加载只更新编辑器；编码和 TX 仍需各自明确操作。删除单项不影响其他项目。浏览器 profile 与 origin 范围，不提供账户级隔离或站端同步。扩展既有 sstv-image.spec.ts。单独 TypeScript 5.8.3 严格编译通过，文件 blob 与远端一致；完整浏览器及包测试仍待 CI。
- 分发包 `bfbde57` 实际 DLL 审计：libserialport-0.dll 内嵌 0.1.1 源路径，SHA256 `87738038eaff5bd58ac3aedced0dccf4604bbd52d0254b1961c4a337580c585a`；libxml2.dll PE version 2.9.12，SHA256 `eaf75f9bff316652c1e68ab83a30b70cf9ed48c8226e9daae8d87c0a9a90078c`。新增对应上游 LGPL-3.0 文本与 libxml2 Copyright，Git blob 与上游标签完全相同；README 加入 SoapyPlutoSDR、libserialport 与 libxml2。文件来源仍需精确构建 provenance，不能把通用上游源码地址当作全部 copyleft 对应源码已验证。
- sdrplay_api.dll SHA256 `7264e9497080c8cbc8eec27f45139643e2d2e99c5759a802c2f1bd81806e2ddd`：未从包内确认相应厂商版本与随附 EULA；保留已有 RSP 支持，不声称已完成再分发条款验证。
- Icom 官方 IC-9700 CI-V Reference Guide v3a 第 4、5、11、24 页：07 00/01 可选择 VFO A/B，25/26 的 00/01 仅寻址当前/未选 VFO 的频率/模式，1B 00 与 16 42 未定义同类直接寻址。不能用 MAIN/SUB 选择模拟非 SAT SPLIT TX tone。尚未建立对等频率/模式 VFO 身份及异常恢复实证，保留既有支持的 SAT/Simplex/DUP、SkyCAT 和原 Standalone 路径。
- 保留原发布范围：Standalone IStationClient 完整适配、原生 RC-3040S 管理与校准、其他型号专有 CAT 命令仍需单独迁移；不新增实机、长时或 WAN 专项强制验收。新提交全部适用 CI、实际集成包和最终质量门未完成前不合并或宣称 RC 发布。

## 2026-12-02 SPLIT 音调增量

- `1f300e80` 的 Web 构建、Compile Check、aislop 与 authenticated browser smoke 均已通过；浏览器日志明确执行 `afc-manual.spec.ts` 与 `sstv-image.spec.ts`，12 项通过。整包尚待最终完成。
- `7de56fd` 至 `16dc1d6`：实现上述 SPLIT 音调事务、持久化 RX VFO 身份选项、Foundation UDP 回归（A/B、OFF、NAK 后恢复、相同快照需明确身份）及真实 Device IPC + 模拟 Icom UDP 回归（FM 发射前重应用、RX VFO 音调保持不变、OFF）。新代码的完整编译、回归及 aislop 尚待对应 HEAD CI；不将旧 SHA 通过当作本次通过。
- 完整 Standalone IStationClient 适配、原生 RC-3040S 管理/校准、其他型号专有 CAT、SSTV 跨客户端互操作、部分原生依赖确切来源及许可仍未关闭。不得标记全部 P1–P2 完成。未合并、未发布。
