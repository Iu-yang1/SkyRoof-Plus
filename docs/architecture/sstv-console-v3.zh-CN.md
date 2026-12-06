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
