# SSTV Console V3 — 接收与发射工作台重构

## 目标与现有证据

基线：master 26abc50。以 MMSSTV 的 RX、Sync、History、TX、Template 工作流作为参照，但不移植未经许可的实现。

- SstvToneSpectrum 的实际区间原为 900–2400 Hz，SstvTxToneReference 的标记按 1000–2500 Hz 绘制，造成 100 Hz 坐标差；原控件只读。此次修正共用频率坐标、扩展至 600–3000 Hz，并新增拖动/滚轮 AF 校频。保留 1 Hz 数字输入和 ±500 Hz 现有校频范围。
- 1500 Hz 是常见宽带模式黑电平，1900 Hz 是视频中心，1200 Hz 是行同步，2300 Hz 是白电平。1750 Hz 可以是操作参考但不改变协议常量。窄带模式须使用自身定义。AF 校频、RF/CAT 调谐、时钟偏差须分离。
- Native Robot/PD 经过 AF→合成 FM IQ→SkySignals；扩展模式经过 SstvLiveRasterReceiver，两条接收链独立管理 VIS、行同步和频偏。当前两级 shifter 会在 VIS 后改变 AF，扩展路径还自行估计 offset；必须用独立录音测试是否发生残余偏差/重复补偿。
- ManualStartReceive 对 native 模式只显示状态并返回；不是手动解码。AutoVisEnabled 不等价于完全关闭扩展 raster 的内部频偏调整。原 slant 仅用于 WAV 回放，缺少在线时间基准估计与重绘。
- Web SSTV 为发送工作台，接收在 TelemetrySstvAssembler，后者只走 SkySignals native 解码器。不能宣称所有客户端具备 43 种模式完整收发能力。

## P0：接收正确性

1. 统一 AF/RF 坐标、模式参考谱线与手动偏移；区分 USB/LSB 与 FM，FM RF 偏移不得等同 AF 音调偏移。实测输入音频、滤波器、时间戳。
2. 建立唯一的接收频偏状态（manual、VIS initial、line-sync tracking）；控制自动锁定的生命周期、重捕获、关闭后真实手动接收；原始 PCM 留存，避免重复补偿与 VIS 头部分段失真。对 native 黑盒可比较替代实现，而非无证据删除。
3. 模式定义统一含标准/扩展/窄带 VIS、行同步位置、颜色空间、时序。手动无 VIS 从同步脉冲捕获并锁定模式；丢行后重同步。扫描相位和采样钟 ppm 独立。
4. 验收：独立编码器或真实录音、逐模式 golden images、±500 Hz 静态频偏、斜率和 AWGN/QSB、噪声/语音误触发、分块与掉包、半途接收。报告 VIS 命中率、误触发率、锁定时间、行对齐、PSNR/SSIM、色差；当前暂无独立实测结果。

## P1：MMSSTV 风格接收/同步与发射

RX 实时频谱及 AFC、信号强度与同步状态、暂停/停止、手动模式、重绘；Sync 页提供行同步图、phase、自动/精细 slant、手动 clock ppm、从 PCM 重解码；History 保存原始 PCM 与图像、模式、时间和校准参数。TX 图像画布、裁剪/缩放、文字层、模板、历史、模式跟随最近 RX、CW/FSK ID、发送音量和实际时间/进度、STOP；沿用既有 PTT 事务与租约。不因缺少实机测试而禁用已有功能。

## P2：统一客户端及卫星增强

本地 Desktop、Station Desktop、Web 使用同一接收契约、模式、DSP 状态与图像归档，Web 不另造浏览器解码器；新增浏览器 RX/Sync/History/Template 交互，支持波形、图像、日志与 ADIF 互通。复用卫星多普勒模型及真实 CAT/IF 坐标，区分解调残差与转发器基准偏差；可选择是否将已验证的频偏转为 RIT。默认仅修正 AF，不改 TX AFC。

## 当前迭代范围

仅提交第一阶段频谱几何、可交互 AF 调谐与单元/UI 测试。未实现上述完整 P0–P2，未修复 native 手动启动、在线 slant、AFC 双路径或 Web RX；后续通过分阶段独立测量确定算法改造。正式合并前须运行完整 CI 与 aislop，不修改基线；物理台站接收待测。

## 参考

- MMSSTV 原始英文手册：https://github.com/n5ac/mmsstv/blob/master/EMMSSTV.TXT
- QSSTV RX：https://qsl.net/on4qz/qsstv/manual/_r_x_s_s_t_v.html
- MMSSTV Sync/Slant：https://www.slowscantv.com/information/mmsstv/sync-slant.php

## P0 第二轮：频偏所有权与头部时间轴

- 扩展 Raster 直接消费手动校频后的 AF，由本身 VIS/行同步估计频偏；native Robot/PD 独占第二级 AF shifter。关闭 AFC 同时停止两条路径自动修正；新手动频移以相对坐标更新活跃估计。native 图像结束清除旧修正。
- AVT 等长头部的 VIS 识别可能早于图像实际开始；保留待跳过样本数，不再将后续头部误当第一行。native VIS 不再强制禁止扩展识别 30 秒。
- 频率鉴别有效范围扩至 650–3000 Hz，保留原像素频率定义。新测试包含 AVT 在线回归及 AFC 关闭状态。
- MMSSTV 手册明确 1750 Hz 是中继 Tune TX 音；后续独立实现。上游 README 声明 LGPL，文件 ClockAdj.cpp 明确 LGPL-3.0-or-later，仓库标签 GPL-3.0；本轮为独立 C# 实现而非复制上游源码。待逐文件核实授权及第三方声明后再直接移植。

## P0 第三轮：手动同步接收

- 操作员选择 Robot/PD、Martin/Scottie 或扩展模式后，等待两个符合该模式周期的同步脉冲，再从已缓存 PCM 对齐扫描起点；AVT 无行同步，仍按操作员指定起点。丢失原始 VIS 后只能恢复后续扫描行，无法补回已丢失图像。
- Robot36 以分隔音区分 Cr/Cb，跨相邻行重建色度；Robot72、PD 使用既有 native mode spec 的扫描段时序。保留自动 VIS native DLL 路径，先验证新手动路径，不直接替换已验证接收器。
- 独立合成同步脉冲覆盖 Robot36/72、PD、Martin、Scottie，不依赖 SkyRoof 编码器；当前无真实空口金样。高精度在线 slant、自动模式周期分类、重捕获仍是待办。

## P0/P1 交界：行同步时钟模型

- 新增独立行同步测量与最小二乘时钟拟合（至少 16 行才报告锁定），分开估计频偏、扫描相位、ppm 和 RMS。相位预测和持续采样钟偏移用于托管 raster 的下一行边界；按名义长度重采样频率值，不改变像素协议。
- 增加 Sync/Slant 控制对话框，实时读取同步统计；手动 ppm 与自动 slant/resync 分别控制，自动 slant/resync 初始关闭供软件/实机比较，原生自动接收仍沿用 SkySignals 路径。此处还没有完整 RX 缓存重绘、自动模式分类或历史同步图。
- 独立合成频率/时钟数据测试静态相位、±ppm、错误观测拒绝及同步测量，未声称达到 MMSSTV 2 ppm 实机精度。

## P1 接收缓存与重绘

- 每次 RX 会话保留最近 540 秒校频前 PCM16 AF，按块滚动淘汰；有明确 VIS 或人工同步起点时选取最近图像区间，音频中断清空时间轴，不拼接不连续录音。未保存时仅内存存在。
- Sync 控件增加保存原始 WAV、相位毫秒数与基于原始 AF 的重绘。离线 Raster 支持 native Robot/PD 以及无 VIS 的人工接收缓存；允许手动 ppm/相位校正。手动频移与已识别 VIS 残差分开处理。当前缓存不足一幅完整图像时重绘会报告录音不足；不能补齐已丢失部分。
- 新增缓存起点、淘汰、断流重置测试。尚无历史录音长期持久化、自动高精度全图拟合后重绘或独立真实录音验证。

- 独立 TX Tune 波形发生器，默认 1750 Hz，可调 300–3000 Hz 与持续时间；同一 Desktop/Station 发射事务、STOP/PTT 清理，不依赖图片、不改 SSTV 编码协议。新增 1500/1750/2300 Hz 波形测试。Web TX Tune 尚未接入。

## 本轮集中开发：P0/P1/P2 联动

- P0：增加基于 4 个周期一致同步脉冲的自动模式判别（仅宽带、模式唯一时触发）、新 VIS 重启、持续失锁停止；支持托管 Robot/PD 自动 RX 的显式选项。保留原生自动 RX 兼容路径。补充模式判别合成数据测试；相近行周期不强行猜测，窄带仍依赖 VIS 或手动选模。
- P1：同步趋势图、手动/自动参数、接收模式跟随、TX 采样钟补偿和波形幅度设置。TX ppm 通过连续相位振荡器同时修正样本数和音调，默认 0 ppm、100% 原波形电平。Desktop TX 显示已提交给音频缓冲的时长，不声称为射频实际扫描进度。保留既有图文模板、图库和交换格式。
- P2：Remote DSP 引用同一托管 Raster 源码，新增 AF 配置字段（原 IPC 编号保持），Web SSTV 工作台增加 RX/Sync/History、手动谱线拖动、模式与 AFC、时钟控制、TX Tune 及编码校准。使用现有 Station telemetry receiver，而非新增未仲裁的 RX 所有者；START/APPLY 可能替换遥测配置。原始 IQ 仍保留 native 解码。Web 端新增原始 AF 归档和上传 WAV 的离线重绘；射频坐标校准仍待完善。
- 上一 HEAD 编译及测试通过；aislop 两处 index-loop 已改写；完整包 Q65 失败证据：worker lead 16998.590 ms，key confirmation lead -1008.835 ms，PCM first wake 1008.872 ms；该故障独立于 SSTV，未改变 80 ms 限制。本轮先集中构造变更，不单独 dispatch CI。
- 剩余：独立实际空口波形的 43 模式协议/图像质量验收、窄带无 VIS 分类、严格时间对齐的 RF/RIT 联动、原始接收历史跨端存储及全套 MMSSTV 高级滤波/模板图元等，不能以已有代码覆盖代替功能验收。

- 已接入同 AF 接收配置的在线更新（不重建 DSP），手动模式改变或切换 native/managed 时重新捕获。新增 ReplaySstv RPC、HTTP 及 Web 重绘操作，复用 Desktop 离线解码器，支持 phase/ppm/AFC/无 VIS。Station AF 可选择归档原始 WAV，地面 NORAD=0 的图像和录音同样可检索；新增 IPC replay 回归。尚未实施跨设备模板存储及真实 RF 时间坐标校准。此次提交使用 `[skip ci]`，按用户要求先集中开发，P0–P2 剩余项完成后才触发最终 CI。

## P0 补充：窄带无 VIS 自动捕获

- 1200/1900 Hz 分开累计同步脉冲，候选模式必须匹配同步频率、行周期、脉宽及唯一性。窄带检测窗口收窄，区分 2044 Hz 黑电平。
- 鉴频器新增有效载波状态，不能将静音的 1900 Hz 回退值当作窄带同步。在线 raster 的无载波窄带像素使用中间色阶，行同步测量不把它当成同步。失锁保留最后的时钟拟合。
- 增加六种窄带模式的独立合成无 VIS 波形测试、周期性静音拒绝及手动捕获回归。尚未执行 Windows CI，亦不代表真实空口全模式质量验收。其它 P0–P2 剩余项仍开放。

## P1 补充：本地 TX 输出时钟

- Desktop WASAPI 使用设备实际渲染字节位置和输出格式计算时间，而不是 WAV reader 的预读位置。由发送时冻结的 mode 与 TX ppm 映射到已渲染扫描行，跳过 VIS/AVT 头，识别尾部不增加行数；Tune 仅显示实际 AF 时间。Station Desktop/Web 尚无等价的流式设备进度契约，仍以事务回执为准；声卡渲染不等同于 RF 测量。
- Q65 定时发射补充独立 key wake、命令门等待、孤儿 PTT 恢复、BeginAsync、确认余量日志；不改 80 ms 截止时间及 PTT 仲裁。尚未定位 1008.835 ms 迟到的具体子阶段，不能宣称根因修复。

## P2 补充：Station 共享库存

- 使用既有 schema=1 的 SSTV 交换格式；Station Core 独占持久化所有权，单条记录以 GUID、原始交换字节和元数据目录原子提交。每次显式保存新增独立记录，加载不会触发 PTT；删除明确指定记录。Web HTTP 与 native gRPC 共享同一库存，远程访问限制为既有 Operator/Administrator 权限。本机离线库存不自动上传。
- Station Desktop 增加共享草稿保存/读取/删除，Web 增加共享图片、模板和联合草稿保存。新增进程间 native/Web 互读写回归。当前图元仍为 schema=1 的文本层，不宣称完整 MMSSTV 复杂图元/透明色兼容；尚未执行编译和 CI。

### P0 视频鉴频与电平（未验收）
- 标准、快速、低噪声三种视频鉴频预设；低噪声采用四采样相位差，三阶复数低通可切换。同步路径保持默认；视频参数在下一帧生效。
- 黑白电平独立频率标定（宽带及窄带按各自协议端点）；按低频群时延近似补偿采样位置。Desktop/Station Web 在线以及 Desktop 缓冲重绘接入，native IQ 和旧 native decoder 不使用此路径。未完成远程重绘选项传播以及独立实录质量比较。
- 新增独立正弦鉴频及两点标定单测，尚未运行。

### P1/P2 补充（尚未验收）
- Desktop / Web 文字层不透明度 0–255，阴影同步变化；交换 schema 1 增加可选 opacity，旧记录默认 255，共享库存保留原始交换数据。
- Station replay RPC、Host 与 Web 重绘传播视频滤波及黑白点参数。
- 仍开放：全 43 种模式独立协议和实录图像质量、完整 MMSSTV 图元/透明色键/库存引用、远程 TX 逐行进度、实际 CAT/IF 坐标及卫星 RIT 联动、Q65 PTT 延迟根因。未将这些项目标记完成；真实 RF 与实机验收均未进行。

### 本批次验证状态
- 独立 JavaScript 数值复算（不是 C# 单测运行）：四组稳态 1200/1500/2044/2300 Hz 测试平均鉴频误差 <0.001 Hz；六种窄带周期脉冲锚点误差不超过一个采样点；静音间隔反例无有效同步脉冲。没有模拟衰落、真实图像或噪声阈值证明。
- 增加透明度序列化兼容回归。当前批次单独集中触发开发 CI，目的是尽早发现编译及集成回归；不是全部 P0–P2 的最终验收。仍保持 Draft，不发布、不合并。


## 后续回归与远程发射进度（本轮）

- 63f19a3 的 CI 最终为 13 成功、6 失败；DSP AF、Recorded IQ、Recorded RF 和集成包均在严格编译阶段遇到 SstvVisAfcDetector.dataBit CS0414。已移除未使用字段；修复浏览器图库标签歧义及上一轮 aislop 报告的六项新增问题，不修改质量基线。
- Q65 定时发射改为独立 key worker 在原定绝对截止时刻发起既有 CAT 事务；硬件 PTT 确认后直接唤醒 PCM worker，避免依赖外层线程池 continuation。保留原 800 ms key lead、80 ms PCM lateness 限制和 PTT 租约。该变更需要完整集成包回归，尚无实机通过结论。
- 新增只读 ReadTimedTxProgress 与按 job/principal 隔离的进度记录。Icom LAN 使用成功提交的源样本数（重采样映射），WASAPI 使用输出设备渲染位置；不把两者称为 RF 回读。查询不访问 CAT、不占用设备命令锁；事务结束删除活动进度，最终状态以原发射回执为准。
- Desktop 与 Web 使用同一进度接口，按本次编码的模式、头部、扫描周期、每扫描行数及 TX ppm 映射扫描进度；外部 WAV 仅展示 AF 时间，不推测模式。进度查询失败不取消正常 TX。新增进度权限隔离、范围、结束生命周期以及 Web VIS/双行/ppm 边界测试。
- 新增 43 模式直接频率扫描线 fixture，独立于 TX encoder 和 VIS encoder，检验颜色分量顺序、横向位置与行时序一致性。模式常量仍来自产品 catalogue，故不等于外部协议时序认证。新增 4 组含高斯噪声、慢衰落、频偏的纯音鉴频回归；未获得 C# CI 结果或真实录音的 PSNR/SSIM。
- 剩余：完整 MMSSTV 图元、透明色键及图库引用编辑；真实 CAT/IF 样本历元对齐及 RIT 联动；外部编码器/真实空口 43 模式全图验证；最新 HEAD CI/aislop/Q65 实际验收。保持 Draft，不合并、不发布，不把尚未运行的测试标记通过。


## P0–P2 收敛批次（9fe708d 后）

- 基线 CI 为 16 成功、3 失败；集成包 C# 测试 2251/2252，唯一报告失败为 CW 慢推理积压测试。已将同步 CW inference 放入独立 LongRunning worker，测试替身 watchdog 延至 30s 而保留 8s 业务断言。Q65 保留原 deadline 和 PTT 事务，独立启动异步 key transaction，移除同步等待异步结果。修复 RemoteSstvTransmitSession 复杂度及浏览器图库选择器歧义；不修改 aislop 基线。
- P0：新增公开 M2/S2 时序独立 PCM 四象限完整图像回归（±250 Hz，headerless，逐通道误差阈值 25）。参考 https://sstv.org.uk/docs/modes/detail/martin-m2/ 与 https://sstv.org.uk/docs/modes/detail/scottie-s2/ 。不使用产品 TX encoder 或时序表生成；原 43 模式行测试仍保留。尚未运行新测试，也未取得全部模式外部独立实录和 PSNR/SSIM。
- P1：本地和 Station Desktop 的模板图元编辑、Web 图层编辑支持 rectangle/ellipse/line/image、几何位置、颜色、不透明度、stroke、色键 RGB 容差、排序删除、图片快照；使用 schema 1 可选 graphics 字段，兼容旧模板。每模板最多 16 图元、图层 PNG 最长边 320px、累计 1MiB，以控制旧图库交换和内存开销；本地库文件上限调整至能容纳原 100 模板数量限制。不是 MMSSTV 私有模板格式的二进制兼容实现。
- P2：采样块 EndUtc 与 raster absolute sample index 绑定，接受行同步测量后形成原始 AF offset，冻结观测历元，不使用 UI 收到消息的时间。Station audio frame 新增 optional UTC 字段；旧客户端仍可接收。Station Desktop / Web 根据前后 CAT 读回、模式、事务 epoch、显式输入的 AF 延迟与卫星模型重放计算 RX 目标/RIT；通用 RX sample IPC 新字段不替换已有 CW 字段。Local Desktop 复用 CAT timeline、模型与已知 IF demodulation；普通 AF 需可信 mode 回读。FM 音调不等同 RF。保持默认仅 AF 修正，用户主动操作才调整 RIT。未通过真实 RF/IF 链路标定，delivery timestamp 不等同 ADC hardware timestamp。
- 新增 C# 模板 roundtrip、透明色键及 CAT 几何测试和 Web 纯函数测试。全部新测试尚待本轮 CI。外部实录全模式验收、真实 CAT/IF 时间坐标及固定延迟标定、MMSSTV 私有格式完整兼容、实机 Q65 PTT deadline 仍是开放验收项。不得以代码完成代替验收。PR 保持 Draft，不合并、不发布。


## 3e6602d 回归与质量修复

- 20 项 CI 中 17 项成功。Compile Check 和 Integrated Package 已编译通过，但各自单元测试 2258/2260；共同失败为 Scottie S2 -250 Hz 独立 PCM 图像测试（首个超限通道 26，原限制 25）。另外分别出现旋转器子进程启动超时与 Trapezoidal waypoint 调度不足。Web Build、Browser Smoke、真实 CAT 模拟集成、Station E2E 已通过。
- Scottie S2 的公开扫描时间 88.064 ms、9 ms 行同步、1.5 ms separator/porch 保持不变。引入仅用于视频鉴频的六采样延迟平均 H(z)=(1+z^-6)/2，48kHz 时在 4kHz 处产生零点，新增群时延 3 samples (62.5us)，通过像素采样时间补偿。VIS/行同步保留原鉴频器。Python 独立数值复算抽样最大 RGB 通道误差：Scottie S2 30→10，Martin M2 15→2；不是 C# 实测或空口金样。保留 25 误差阈值，新增独立稳态纹波测试。
- 接收会话拆分为 generation-owned ReceivePipeline 与事件路由，保持原有 PCM 断流重置、AF 频偏所有权及 native/managed 模式行为。同步/图像回调仅当前 generation 发布。透明图层 PNG 缺失改为显式数据异常，不修改 aislop 基线。
- NativeRotatorWorkerTests 使用 xUnit DisableParallelization 独占集合，隔离 CPU-intensive DSP fixture；不延长启动/运动 deadline、不取消 STOP 与 waypoint 安全断言。尚不能确认旋转器生产故障是否存在，须以复验结果为依据。
- 最新代码集中触发 CI，保留 Draft。真实全模式录音、完整 MMSSTV 私有格式兼容、物理台站 AF/IF 时延标定与 Q65 完整包仍未验收。


## 06c3bc0 集成验收与合并准备

- 20 项 PR workflow 中 19 项通过，Windows Compile Check、Integrated Multi-Process Package（含 desktop build、Q65 runtime、packaged E2E、integrated distribution）、Browser Smoke、独立 DSP、Recorded IQ/RF、真实 CAT 集成均成功。Scottie S2 独立 PCM 与旋转器实时回归未再报告失败。
- 唯一失败为 aislop 对 ReceivePipeline.ProcessNative 的 csharp-index-loop 提示。将输入遍历改为 foreach 并用独立输出索引，保持样本顺序、相位累积和数组长度不变，无质量基线调整。本提交需最新 CI 复验。
- 合并范围为当前已实现且经 CI 验证的 SSTV V3；不宣称全部 43 模式获得独立真实空口认证，不宣称 MMSSTV 私有模板二进制完全兼容；实机 CAT/IF 固定时延与 Q65 RF 验证仍属开放项目。不发布 Release。
