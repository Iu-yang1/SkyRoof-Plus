# RX AFC V4 — Acquisition-first Adaptive AFC

基线：TX AFC V3 合并提交 f8ab930。范围仅 FM、SSB、CW、FT4；不改变 TX AFC V3 校准、持久化、CW 键控或其他数据模式。

## 原则与架构

优先正确快速捕获，粗锁后再提高精度。区分首次观测、正确目标锁定、实际调谐完成三种延迟。轨道预测、IF 样本历元、CAT 读回和 RF/IF 极性统一坐标；DSP 估计、目标关联、状态估计和设备调谐分离。模式专用测量器共享状态估计。ACQUIRE → COARSE LOCK → FINE TRACK → COAST → REACQUIRE；失锁优先局部预测重捕获。

采用残余频偏/漂移率二状态 Kalman，F=[1,dt;0,1]，Q=q*[dt³/3,dt²/2;dt²/2,dt]；R 来自估计器校准方差与窗口重叠，创新一致性自适应 q。RF 残余 = CAT 对应 RF + IF 极性×(实测 IF−目标 IF)−轨道预测 RF。CAT 频率变化不得被估计为目标漂移；时间不确定时不把读回当成独立精确测量。

## 阶段与验收台账

|阶段|项目|验收|状态|
|---|---|---|---|
|P0|RF 坐标/时间戳|CAT 步进、延迟、极性、变频、采样中点回归|部分：残差坐标函数与 CW 子窗历元已实现，Desktop/Station 同历元轨道模型已接入；CAT 过渡窗和模拟闭环待验证|
|P0|流式 DDC / 环形缓存|分块等价、连续相位、FIR 状态、掉样重置|部分：Adaptive CW 已接入 Desktop/Station 样本序号及增量 DDC；其他模式待接入，CI 待验证|
|P0|多阶段状态机|粗锁不等待精锁、掉信号预测、重捕获|粗锁/精锁/保持/重捕获已接入，CI 待验证|
|P0|自适应 Kalman|协方差 PSD、创新门限、漂移、重复窗口证据|部分：纯数学核心及测试已实现，实时 RF 控制器已接入；CI 待验证|
|P0|CW 快捕获|40–80 ms 强信号窗；弱信号 160–640 ms；局部 ML、键控|部分：Adaptive 短窗、局部 ML 已接入，CFAR 标定、键控、宽搜索待实现；CI 待验证|
|P1|FM|信道化、鲁棒鉴频与频谱中心|待实现|
|P1|多目标关联|Track ID、GNN/PDA、交叉与干扰|待实现|
|P1|CAT 双环|读回闭环、粗调与细调、软件 NCO 仅适用本地 DSP|待实现|
|P1|FT4|流式 Costas 同步、频偏/漂移、时隙与目标身份|待实现|
|P2|SSB 无 Pilot|相对频移、谐波盲 CFO；不可观测时不伪造绝对频率|待实现|
|P2|SSB ML 增强|独立语音集评估，与传统方法比较|待实现|
|P2|Desktop/Station 统一|同一核心、同一回放测试|待实现|
|P2|性能基准|Monte Carlo 与真实 IF 回放、aislop、构建|待实现|

## 指标（目标而非测量结果）

|模式|较强信号首次捕获|粗锁误差|精锁 RMSE|状态保持|
|---|---|---|---|---|
|CW|40–150 ms|10 Hz|0.2–1 Hz|5–15 s|
|FM|80–250 ms|100 Hz|20–50 Hz|3–10 s|
|SSB 无 Pilot|300–1000 ms|50 Hz|10–30 Hz|3–10 s|
|FT4|200–500 ms|5 Hz|0.5–2 Hz|15–30 s|

指标必须报告信号强度/带宽、P50/P95/P99 捕获时间、正确捕获率、单位时间虚警率、错误目标切换率、重捕获延迟、CAT 次数和实际调谐延迟；未锁定试验单列，不只报告成功样本。

CW C/N0 0–40 dB-Hz、6–50 WPM、5–100 Hz 间隔、目标相对干扰 −20…+20 dB；FM C/N −10…+30 dB（标注带宽）、±1.5/2.5/5 kHz 调制与邻道；SSB 多说话者、浊音清音静音、C/N −15…+30 dB、偏移 ±20…1000 Hz；FT4 SNR −25…+10 dB（2.5 kHz）、时偏 ±0.1…1 s、漂移 0…20 Hz/s。公共：初始偏移 ±50/200/500/1000/3000 Hz，CAT 延迟 0–1000 ms，掉信号 0.1–15 s、采样钟误差、轨道误差、轨迹交叉。

## 参考设计资料

- Rife & Boorstyn, IEEE TIT 1974, https://doi.org/10.1109/TIT.1974.1055282
- Kay, IEEE TASSP 1989, https://doi.org/10.1109/29.45547
- Aboutanios & Mulgrew, Fourier coefficient interpolation (2005).
- GNSS-SDR tracking: https://gnss-sdr.org/docs/sp-blocks/tracking/
- SDRangel frequency tracker: https://github.com/f4exb/sdrangel/tree/master/plugins/channelrx/freqtracker
- WSJT-X FT4 protocol and synchronization source: https://wsjt.sourceforge.io/
- EUSIPCO 2022 SSB CFO: https://eurasip.org/Proceedings/Eusipco/Eusipco2022/pdfs/0000289.pdf

以上为设计参考，不直接复制第三方实现。历史讨论中的数值实验不是本 PR 的验收证据；须保存可复现脚本、随机种子、数据和 CI 输出后才能标记通过。保留既有 AFC 极性、CAT 时间线及 TX AFC V3 回归测试；未实测的设备行为注明边界。

### P0 第二阶段进展

- RF 模型、CAT 样本历元、绝对修正目标与 Kalman 已接入 Desktop/Station；已添加双极性、延迟读回、窗口重叠、失锁、重捕获的回归测试。预测 IF 搜索中心根据实测 CAT 步进平移，不重新选择目标。
- CW 观测的可用历元与实际测量中心分离，避免较短无效窗口阻断后续长窗弱信号捕获。
- 已进行独立 AWGN 数值复算：每组 48 次、25 WPM 键控、C/N0 20 dB-Hz 时，原检测规则 1/48 正确捕获，调整后的规则 44/48，P95（正确捕获样本）450 ms；25 dB-Hz 时 47/48，另 1 次误捕获；30 dB-Hz 48/48、P95 50 ms。此为独立 detector 模拟而非运行 C# 或完整闭环，不作为最终虚警率证明。实际 C# 测试及 CI 待验证。

### P1 第一批：FM 信道化

Adaptive 模式的选定 FM 候选使用独立窄带 DDC、FIR、原始谱噪声估计及 Huber 分段鉴频；RF 预测搜索中心随 CAT 读回更新。未选定 FM 保持原宽带检测路径。当前选定信道采用 ±3 kHz 低通，宽 FM、自适应带宽、未选定多候选自动检测和 GNN/PDA 仍待后续完善。已添加双信道强干扰模拟回归。全模式 Adaptive IF 复用流式 DDC，CI 待验证。

### P1 FT4 第一版

增加独立 FT4 RX AFC 模式，Desktop 在高级设置显式启用、Station/Web 可选 FT4。依据 WSJT-X 同步数组与 33-symbol 组间距，使用窄带 DDC 和非相干符号相关，在解码前产生选定基音的频偏观测。单同步组不作为高置信瞬时 CAT 修正，后续独立组确认；RF Kalman 保持 20 s。新增正/负频率轴及恒载波拒绝测试。仍需真实 GFSK、弱信号、时频歧义、CRC 身份确认和运算预算验证；不影响 TX AFC V3 的 own-echo。

### P1 CW 多轨迹关联

宽带候选提取（选定中心 ±3 kHz）、独立 Kalman、矩形 Hungarian/GNN、漏检虚拟列及交叉歧义保持已接入 Adaptive CW。利用 RF 预测中心平移全部 IF 轨迹。初始仍优先操作员选定 ±55 Hz 的候选，完整协方差搜索扩展及 PDA 仍待完善。新增干扰、漏检、CAT 平移测试，CI 待验证。

### P1/P2 输出路径与 SSB 初版

本地 SDR Slicer 更新不再受 CAT 1 Hz 命令去重影响，已锁定状态将残余频率变化率叠加到轨道预测斜率。外接 CAT 仍走原唯一写入路径；独立异步执行器、按设备响应调整的调谐调度未完成。SSB 无 Pilot 增加噪声底加权谱相关、亚 bin 相对频移、峰歧义判断和谐波模基频 CFO 假设。当前仅 Assist，不将不可辨识的统计 CFO 当成绝对载波；远程相对观测传递、用户锚定差分闭环及神经网络评估待完成。新增合成谐波回归，CI 待验证。

CI 修复：FT4 首组存在正反频率轴和 Costas 组置换的近等价峰，使用目标频率/UTC 时隙先验排名，不改变频偏验收范围；补全 Ft4SyncEnabled 英文描述与远程 E2E 的 Kalman 编译链接。此前 CI 的 3 个测试失败及 E2E 编译失败已定位，修复提交仍需重跑 CI。

### CW 独立统计仿真（已运行，非最终集成验收）

运行 `python tools/benchmarks/afc_v4_cw_sim.py`（numpy/scipy），加 `--baseline` 对照旧门限。种子 20261204，480 次/版本，48 kHz 实 IF AWGN，±40 Hz 均匀频偏，连续波/25 WPM 短键控，50 ms 步长，信号前 100 ms 噪声，1 s 观测。正确捕获定义为首次有效观测误差 ≤10 Hz；P95 仅统计正确捕获，RMSE 仅统计误差≤10 Hz 的观测。该模型复现 GNN 前的独立 CW 检测器，不包含完整 C# 实时闭环、CAT 延迟、衰落或多信号；1/960 个信号前噪声窗口出现候选，不等价于误锁率。

原始结果见 `tools/benchmarks/afc_v4_cw_sim_results.json`。20 dB-Hz、25 WPM：旧门限 1/48，调整后 44/48；15 dB-Hz 短键控仍只有 5/48，25 dB-Hz 有 1 次误捕获。后续必须对 GNN 后实际 C# 实现复跑 Monte Carlo 并测完整锁定延迟及误锁率。

### P0 实际生产源码仿真补充

新增无 WinForms 依赖的 net10.0 生产源码链接仿真项目（并非 Python 重写）：54 组 × 24 种子，另 48 次纯噪声试验；真实 48 kHz PCM、流式 DDC、GNN、RF Kalman、CAT 延迟队列及双极性；报告首次正确观测/粗锁/实际调谐 P50/P95/P99、误锁、重捕获、RMSE、写频次数及 DSP 耗时。结果须以新 workflow 实际产物为准。Remote E2E retarget 改为以实际 CAT 读回构造模拟 IF，保持零修正断言；aislop 将输出 gate 诊断到日志，不改变门禁。

### P1 关联、带宽与 CAT 延迟

CW 依据选定轨迹协方差扩展搜索（55–300 Hz），搜索体积调整检测门限；GNN 后进行局部 PDA 似然归一化，歧义时保持目标而非混合不同信号。所选 FM 信道依据两侧连续占用能量自适应扩展半带宽，保持窄带默认；CAT 实际读回估计响应时间，FineTrack 用有界时间前馈补偿，仍由原 CAT 异步工作线程独占写频，本地 SDR 保留独立细调。生产仿真分为三个 CAT 延迟 CI 分片。待 CI 验证。

### P2 SSB 差分闭环

新增显式 SSB relative 模式（默认关闭），Desktop、Station IPC、Web 使用相同控制核心及相对参考历元。以当前实际 CAT 与语音谱为基准，采用 RF 差分 = ΔCAT − Δ轨道 + 极性×ΔIF，累积不确定度；失去相邻参考时重建基准、保留可信修正，不虚构绝对载波。增补双极性、CAT 步进与断链保持测试，Station 状态传递阶段/协方差/漂移率。尚需真实多说话者数据评估。

### 生产仿真首轮实测（da60c68，CI 47294289947）

1296 次真实 C# PCM/CAT 仿真全部运行成功。0 ms CAT、25 WPM：15 dB-Hz 正确粗锁 11/24（P95 3950ms）；20 dB-Hz 24/24（900ms）；25 dB-Hz 24/24（200ms）；30 dB-Hz 24/24（150ms）；35/40 dB-Hz 24/24（50ms）。25 WPM / 20 dB-Hz / 250ms CAT 实际调谐 P95 1100ms；1000ms CAT 1850ms。每个延迟分片同一组 48 个纯噪声种子 96 秒内零错误锁定、零 CAT 写入；不是 144 个独立噪声种子。30 dB-Hz / 40 WPM / 0ms CAT 有 8/24 试验出现过 >10Hz 错误锁定，不能验收通过。已调整宽候选仅用于关联、局部测量认证、CAT 跨窗大步进拒绝和独立短窗非相干积累；须以复测指标评估，不能沿用首轮性能结论。当前仿真已使用实测延迟前馈输出。

### FT4 原生协议波形回归

新增生产 ft4_coder 原生 GFSK 编码 → 12 kHz IF → Costas 早期观测测试，同时使用原生解码器验证完整报文。禁止同一帧已消费同步组再次提供独立观测。此测试尚待 Windows CI；在线 CRC/呼号与 AFC Track ID 的严格关联仍需接入，不能把离线报文通过当成在线身份验收通过。
