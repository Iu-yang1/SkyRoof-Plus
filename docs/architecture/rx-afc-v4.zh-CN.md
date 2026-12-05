# RX AFC V4 — 模拟信号目标跟踪与数字模式解耦

架构决策：2026-12-05，用户确认修正方向。基线 TX AFC V3：`f8ab930`；本次架构修正前完整 RX AFC V4 研究记录和源代码：[523a0da](https://github.com/Iu-yang1/SkyRoof-Plus/tree/523a0dae414f8c3746c8e6f3e165b53b9aae380d)，[历史验收台账](https://github.com/Iu-yang1/SkyRoof-Plus/blob/523a0dae414f8c3746c8e6f3e165b53b9aae380d/docs/architecture/rx-afc-v4.zh-CN.md)。旧结果不是新基线的验收证据。

## 范围与职责

- 公共轨道模型：接收和发射各自的多普勒预测、原有频率写入链路、操作员 RIT/XIT 等保留。
- RX AFC V4：仅 CW、FM、SSB；选定模拟信号的残余频偏估计、目标关联、Kalman、CAT 时间线与前馈、本地 SDR 微调。普通无导频 SSB 只能显式选择相对漂移跟踪或 Assist，不能伪造绝对载波。
- FT4：保持正常宽带多信号解码。单个其他地面台的残余上行多普勒不可直接视为整个接收通带的公共误差，因此删除专有 RX FT4 Costas/业务符号/身份跟踪器及生产控制入口，删除重复 AFC 原生库别名。每信号数字 CFO/漂移补偿是未来解码器内部研究方向，不属于本次 CAT AFC。
- TX AFC V3：保持独立自身回波事件（同报文、时隙、TX AF、RX AF）、转发器极性和 Doppler 响应、校准量持久化、WSJT-X 外部事件和 CW 单次校准。不得依赖 RX FT4 跟踪器。正常 FT4 编码、解码、PTT、发射时序、轨道补偿不改。
- 旧 RX FT4 API 请求明确拒绝，不静默映射为 SSB；旧枚举值用于拒绝旧请求，IPC 废弃字段保留原字段编号。旧草稿实验设置不再暴露。操作员执行 FT4 通联时不启用面向单个模拟信号的 RX AFC；USB/LSB 不是 FT4 活动检测的充分条件，本批次不依据 TX AFC 开关推断数字会话或禁用正常 SSB/CW 功能。

## 原指标（保留，不因范围修正降低）

| 模式 | 较强信号首次捕获 | 粗锁误差 | 精锁 RMSE | 状态保持 |
|---|---|---|---|---|
| CW | 40–150 ms | 10 Hz | 0.2–1 Hz | 5–15 s |
| FM | 80–250 ms | 100 Hz | 20–50 Hz | 3–10 s |
| SSB 无 Pilot | 300–1000 ms | 50 Hz | 10–30 Hz | 3–10 s |

原有 CW C/N0 0–40 dB-Hz、6–50 WPM、5–100Hz 间隔、目标相对干扰 −20…+20dB；FM C/N −10…+30dB、±1.5/2.5/5kHz 调制与邻道；SSB 多说话者、浊/清音/静音、C/N −15…+30dB、偏移 ±20…1000Hz；公共初偏±50/200/500/1000/3000Hz、CAT延迟0–1000ms、掉信号0.1–15s、采样钟/轨道误差、轨迹交叉。报告覆盖率、P50/P95/P99、错误锁定、实际调谐、命令数与全窗口 RMSE；既有统计保持，仍需扩大覆盖，未锁定不得当作成功。实机数据缺口如实记录，按既有约定不强制实机。

## 新验收台账

| 阶段 | 验收内容 | 本批次 |
|---|---|---|
| P0 | RF/CAT历元、流式DDC、状态机、Kalman、重复窗口及极性 | 保留实现与回归，待新HEAD |
| P0 | CW弱信号、常规1296次及三档延迟、纯噪声 | 原种子、矩阵及指标不变，待新HEAD |
| P1 | CW同时到达/已建轨迹、交叉、多目标 | 原216+216次矩阵保留，待新HEAD |
| P1 | FM常规288次、±500Hz压力192次、无目标 | 原种子及噪声序列不变，待新HEAD |
| P2 | SSB相对闭环、真实独立说话者语料、离线学习实验 | 原数据、比较方法及默认算法不变，待新HEAD |
| P2 | Desktop/Station 同输入回放、IPC、Web、正常构建打包、aislop | CW/FM/SSB 保留，待新HEAD |
| 数字模式边界 | 旧FT4 RX请求拒绝、遗留观测不得修改模拟RX会话 | 新增核心与Station回归，待新HEAD |
| TX AFC V3 | 正常FT4编解码、own-echo校准/持久化、WSJT-X、CW校准、发射时序 | 保留正常回归及集成包测试；本次不更改TX实现，待新HEAD |

历史最新完整基线 `53b7caf`：2084/2084 Windows，aislop通过；CW常规3/1296超差、15dB-Hz/25WPM三延迟17/16/17正确、P95 4850ms；同时到达169/216曾正确、128超差，已建214/216、22超差、实际RMSE9.96Hz；FM常规156/288曾正确、0超差，±500Hz压力8/16组改善；连续SSB真实语料收益不足0.1%。后续 `523a0da` 的CW/FM/SSB集中修正按下述真实闭环结果处置。FT4历史未达标结果保留在历史台账，明确为已取消的应用需求，不视为通过、不用删除用例冒充算法改进。

本批次完成后触发全量构建、统计仿真、真实语料及集成包。功能修改与验收通过严格区分；不合并、不发布直到新的模拟信号性能和数字隔离验收获得证据。

## 参考

- Rife & Boorstyn, IEEE TIT 1974, https://doi.org/10.1109/TIT.1974.1055282
- Kay, IEEE TASSP 1989, https://doi.org/10.1109/29.45547
- WSJT-X 官方协议及解码说明：https://wsjt.sourceforge.io/

## 新基线实验取舍与数字模式验收

[523a0da 生产矩阵](https://github.com/Iu-yang1/SkyRoof-Plus/actions/runs/47481067767) 已完成，FM 常规190/288曾正确、9超差（原156/288、0超差）；全窗口实际RMSE 214.16 Hz（原17.37 Hz）。宽偏移压力10/16组改善、4组无收益、2组恶化。因此删除新增鲁棒镜像后备，恢复53b7caf已验证Welch路径；不因独立理想模型成功部署生产回退。CW三档CAT延迟弱信号17/13/16正确（原17/16/17），常规3/1296超差、纯噪声零误锁；恢复ab08dd9长窗Hann及原CFAR，保持原选轨实现。CW同时到达165/216、122超差；已建214/216、22超差。CW多目标仍须验收。

[SSB 语料](https://github.com/Iu-yang1/SkyRoof-Plus/actions/runs/47481067789) VoicedBridgeDense 1039/13824合格、947正确、46写、0静音写；RMSE 36.2701 Hz vs 无AFC 36.3003 Hz，改善不足0.1%，不足以支持更复杂生产桥接状态机，恢复53b7caf相对控制与离线七种对照。原研究脚本、桥接实现和负结果保留于历史提交523a0da。正式SSB相对模式仍由操作员显式选择，保留原差分及断链保持回归。

新增普通原生ft4_coder双信号同槽回归：分别编码两条不同报文、混合至同一AF通带、宽带解码两条报文，并以指定自身报文的解码AF验证现有EchoCalibrationMath校准；不依赖已移除的RX FT4跟踪器或重复DLL。该回归覆盖普通解码和校准数学边界，实际在线报文时隙/来源匹配仍由原TX端到端测试覆盖。旧FT4 RX伺服拒绝测试明确先建立非零CW修正，再验证遗留观测无法改变它。保持现有FT4发射/回波实现，不因移除FT4 RX功能而取消正常数字模式回归。

## 2f37acd 完整验收结果与下一轮修正

[Windows](https://github.com/Iu-yang1/SkyRoof-Plus/actions/runs/47483228395) 2064/2064；全部11项CI、aislop、跨端、集成包通过。[生产矩阵](https://github.com/Iu-yang1/SkyRoof-Plus/actions/runs/47483228327) CW 30–40 dB-Hz首次观测P95 50ms、全Locked RMSE 0.44–0.99Hz；常规3/1296曾超差；15dB-Hz/25WPM正确17/16/17，每组24次、P95 4850ms。CW同时到达165/216曾正确、122曾超差、实际CAT RMSE20.38Hz；已建214/216曾正确、22曾超差、实际9.96Hz。FM常规156/288曾正确、0曾超差、实际17.37Hz；±500Hz 96/192曾正确、0曾超差、实际195.90Hz、8/16组改善。纯噪声每延迟48次（相同种子）、邻道/无目标48次均无误锁/写入。FM常规有效组首次观测P95 300ms包括100ms无目标前导，按信号实际出现为200ms，不以此误判强信号捕获。新增并列时延统计，历史字段不变。

[真实语料](https://github.com/Iu-yang1/SkyRoof-Plus/actions/runs/47483228391)：Classical 2/7168合格、0写、实际36.4863Hz等于无AFC；最佳离线ModuloDense 36.2716 vs 36.3003Hz，仍无实质收益。继续维持SSB显式相对模式，不将抑制载波的不可辨识绝对CFO当作验收通过。

本轮代码修正：CW GNN在观测实际孔径内检查轨迹交叉（包括回调时已分离的旧孔径），防止竞争轨迹被混合峰污染；已建立目标经宽谱关联但局部全搜索被更强邻道夺走时，使用原孔径局部连续频率重新估计，而非直接返回预测/原始宽谱峰；保持原CFAR及未建立目标路径。新增延迟交叉及强邻道回归。FM、SSB、TX和正常FT4生产算法此次未改；不降低原指标。新提交的验证结果待实际CI，以上数据只属于2f37acd，仍不可合并或发布。

## ea21f56 生产复验：保留可验证的交叉修复，撤回局部重新拟合

[生产仿真](https://github.com/Iu-yang1/SkyRoof-Plus/actions/runs/47487020555)：常规CW超差10/1296（0/250/1000ms分别7/1/2，原1/1/1），强信号最差Locked RMSE 5.612Hz（原<1Hz）；同时到达167/216曾正确、119超差、实际19.53Hz；已建215/216曾正确、25超差、实际9.20Hz。虽两类多目标实际RMSE下降，但单目标和已建轨迹超差回退，不满足原指标。撤回局部重新拟合与该实验专有回归（历史ea21f56可恢复），保留独立孔径交叉修复及其测试，下一轮隔离验证。弱CW 17/16/17、P95 4850ms未改善。FM常规156/288、宽偏96/192，均0超差；缺失目标与纯噪声零误锁/写入。FM未捕获组往往没有合格观测，不能靠改变锁定门限解决。FM 5kHz偏移+强邻道场景中信号占用频谱重叠，不能假定线性窄带滤波可唯一分离。真实SSB未新增算法，仍待优化。

[Windows](https://github.com/Iu-yang1/SkyRoof-Plus/actions/runs/47487020526) 2066/2066，aislop通过；查询时10/11工作流已通过、集成包仍运行。新轮修正FM弱证据在时间对齐CAT/RF残差坐标累计，保持原IF范围与信号置信度判据，使用CAT不确定度合成后的sigma；未对齐、PTT或极性变化不能积累同一证据。新增两种极性、跨CAT步进、PTT、未对齐和混合孔径回归。保留原统计矩阵、数字隔离、TX、SSB及验收指标。新HEAD待验证，未声称性能已经达标。

## RF/IF 同历元与 DSP 复用研究（2026-12-05）

5832512 完整生产统计：[仿真](https://github.com/Iu-yang1/SkyRoof-Plus/actions/runs/47488239969)、[Windows](https://github.com/Iu-yang1/SkyRoof-Plus/actions/runs/47488239773)。2069/2069；CW常规3/1296超差、强信号最差0.989Hz；同时到达161/216曾正确、120超差、实际20.06Hz；已建214/216、20超差、实际9.96Hz；FM常规156/288、宽偏96/192，均0超差，实际17.373/195.903Hz。SSB未更改，极端场景不宣称达标。

用户允许复用现有 IF→AF DSP 和相关成熟实现，优先建立物理采样/频率时间轴，避免纯参数迭代。以下是源码审计后的实施决策：

| 来源 | 借鉴 | 取舍 |
|---|---|---|
| [GNU Radio stream tags](https://www.gnuradio.org/doc/doxygen-3.7.5/page_stream_tags.html) / [UHD RX metadata](https://uhd.readthedocs.io/en/latest/structuhd_1_1rx__metadata__t.html) / [timed commands](https://uhd.readthedocs.io/en/uhd-4.11/page_timedcmds.html) | sample index、rx_time、rx_freq、显式断流与硬件调谐历元 | IC-9700 CAT 不提供 USRP 等价硬件时钟，保留实际读回区间与不确定性，不假设命令即执行 |
| [WASAPI GetBuffer](https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudiocaptureclient-getbuffer) / [NAudio recorder](https://github.com/naudio/NAudio/blob/main/Docs/WasapiRecorder.md) | 首帧 device position / QPC、timestamp error、discontinuity | 当前项目 NAudio 2.3.0，不能假设 main 的新 API 可用；后续实现原生时间戳适配并保持旧端点兼容 |
| [liquid-dsp NCO](https://liquidsdr.org/doc/nco/) / [firdecim](https://liquidsdr.org/doc/firdecim/) / [freqdem](https://liquidsdr.org/doc/freqmodem/) / [MIT](https://github.com/jgaeddert/liquid-dsp/blob/master/LICENSE) | NCO/PLL、抽取和鉴频 | SkyRoof Slicer 已绑定 liquid-dsp，优先复用，核实现有二进制导出、架构、ABI 与分发许可；不先新增依赖 |
| [SDRangel Frequency Tracker](https://github.com/f4exb/sdrangel/blob/master/plugins/channelrx/freqtracker/readme.md) / [GNSS-SDR FLL/PLL](https://github.com/gnss-sdr/gnss-sdr/blob/main/src/algorithms/tracking/libs/tracking_FLL_PLL_filter.cc) | 信道化快速 FLL/PLL，外层低速 CAT 控制 | 只参考架构，GNSS 已知码/连续载波不能直接套用至键控 CW、FM 语音及无导频 SSB；移植前核对许可证 |
| [Quinn IEEE TSP 1994](https://researchers.mq.edu.au/en/publications/estimating-frequency-by-interpolation-using-fourier-coefficients/) / [Rife & Boorstyn](https://doi.org/10.1109/TIT.1974.1055282) / [Kay](https://doi.org/10.1109/29.45547) | 亚频点 FFT、相位斜率、CRLB及门限效应 | 与现有连续频率搜索做同随机种子配对比较，不能直接保证低SNR性能 |

实际缺陷：Desktop InputSoundcard/LoopbackInputSoundcard 在读取缓存时 DateTime.UtcNow；Station 在 DataAvailable 回调时 DateTime.UtcNow；两者都不是设备首样本时钟。IfAfService 已有 RawIfFrameAvailable（含 discontinuity 与 FirstSampleIndex），AFC 此前订阅丢失连续性信息的 RawIfAvailable。新提交改为复用原始 IF frame 元数据；即使缺失仅10ms网络帧，也重置 AFC 流式 DDC/轨迹代次；未知索引的LAN路径仍按显式 discontinuity。CAT 窗口读回保留中心历元的旧值，利用之后的真实读回判断未知切换区间；唯一匹配的请求可缩紧区间但不是实际执行时间；较长键控孔径不再以1秒半宽截断。新增手动步进、已知请求发生于孔径之后、长孔径及样本索引回归。

下一阶段：①真正 WASAPI device-position/QPC 采样时钟，统一 UTC 映射，处理重采样延迟及网络端时钟不可观测性；②Desktop 与 Station 将带历元的 CAT 坐标/预测传入分析器，而非把 UI 刷新或上一轮 RPC 的 hint 当作当前采样；③可确认的 CAT 段先做 phase-continuous NCO 去旋转，未知切换段不做相干拼接，可分段做非相干证据；④复用 IfAfDemodulator 的复数通道与 Slicer 的 liquid-dsp/DopplerRamp，快速 NCO 内环和慢速 CAT 外环（实际读回反馈，不重复补偿），先在回放中比较，不改变用户默认发射/FT4；⑤复用 CwFrameRidgeScanner/CwNarrowbandCarrierEvidence 的键控时序、相干性、局部脊线作为多目标关联的辅助特征，分别评估同时到达/已建/无目标；⑥FM 复数鉴频 DC 保留分支与 AF 语音 DC blocker 分离，使用信道化/噪声与调制统计，不把AF DC阻断后的音频当作绝对CFO；⑦SSB 使用显式相对先验，保持无导频绝对频偏不可辨识的约束。此提交仅完成连续性及CAT孔径修复，不声称已完成硬件时间戳或原生DSP迁移，现有性能矩阵和门限不变。

## P0–P2 集中实施（一次性提交后运行 CI）

- P0：NAudio [v2.3.0 AudioCaptureClient](https://github.com/naudio/NAudio/blob/v2.3.0/NAudio.Wasapi/CoreAudioApi/AudioCaptureClient.cs) 已公开四输出 GetBuffer，无须升级 NAudio 3。Desktop 独立/loopback、共享 IF→AF USB、Station 使用 native 48k 路径的 QPC 首帧时间和 DevicePosition；TimestampError、短断流与时间基准切换传播至 generation。非原生 48k 及不支持的端点保留原兼容路径，不宣称具备设备时间戳。LAN/远程回放只有本地时间，不能证明远端 ADC/LO 同步。CAT 不确定孔径修复保持。Desktop/Station 依据时间戳历史取 PCM 末端之前的 hint，Station 在真实 CAT 读回历元重新计算轨道模型；旧 IPC 字段保留。所有模式非 legacy 的输入裁剪中心修正。
- P1：从现有 CW Skimmer 抽取相干证据公共实现；IF→AF 与 AFC 共享复数鉴频相位差实现。复用现有 signed FIR，增加 phase-continuous managed NCO（块间频率/线性 rate 更新）与实际 CAT readback handoff；软件频移 = sign * (可信RF修正 - (实际CAT - 同历元model))，并按 PCM 时间取历史软件频移。模拟 AF 内环是显式可选项，默认关闭，避免普通 USB 模式中可能存在的数字宽带业务被修改；显式 USB_D/LSB_D 始终旁路，原始IF与TX自身回波不改。当前 NCO 位于已有边带/IF滤波之后，不能恢复已被物理或软件滤波抑制的信号。暂不替换 liquid-dsp 原生 ABI，采用可在现有跨端 managed 仿真中验证的数学等价相位原语。CW 新增可选重叠时间键控包络相似度辅助GNN，不改变原频率门限和不可分辨交叉处理；FM 新增可选多带宽DDC/鉴频一致性后备，相关估计不得获得强置信度。二者仅进入配对实验，生产缺省不启用，待统计证据决定。
- P2：新增矩阵 --reuse-modes，与原ModeMatrix同种子、全部原分组及缺失目标压力比较；原生产矩阵仍运行；--carrier-estimators 同样本对比 rectangular DFT log-parabolic / Quinn second / Kay prompt / FLL-assisted PLL，覆盖15–40 dB-Hz、0/25/40 WPM、0/10 Hz/s，输出有限估计覆盖率、10Hz内数量、RMSE和P95；这是已捕获窄通道比较，不等同于整机自动锁定。原CW三延迟矩阵增加因果软件内环的硬件/软件组合全窗RMSE，当前只验证软件频率分配，Windows另测真实NCO与IF→AF输出、正负极性及数字旁路。原独立 LibriSpeech 语料、SSB相对跟踪实验、TX AFC V3/FT4/IPC/集成测试保持。无导频绝对SSB不宣称可识别。参考 [Quinn second estimator](https://dspguru.com/dsp/howtos/how-to-interpolate-fft-peak/), [Kay 1989](https://doi.org/10.1109/29.45547), [liquid-dsp NCO/PLL](https://liquidsdr.org/doc/nco/)。

新HEAD的CI与aislop结果以及算法性能尚未验证；硬件QPC仅接收端采样历元，不能代替USB IF内部固定群延迟、网络单向延迟或远端时钟校准，需实机记录。原验收门槛不降低，实验不冒充默认生产性能。

最终批次补充：CW 各 FFT 窗以采样中心的预测频率搜索，跨窗口关联前转换至同一接收坐标；CAT 未知切换孔径不用于可靠相干测量。CW/FM 闭环基准直接输入带时间戳的坐标历史，保持原随机种子及场景。IPC 新增 17/18 字段传递接收坐标与预测频率变化率，保留既有字段编号。NCO 仅补偿已经进入现有 IF 滤波器的模拟信号，不声称重建未知 CAT 切换相位或滤波器之外的能量。

## da75d7e 统一 CI 复验与收敛

16 项工作流全部结束，13 成功；Windows 与集成包均由同一英文设置描述缺失失败（2087/2088），aislop 相对基线新增14项告警、无 confirmed-defect/error。新增采样时钟、NCO、估计器等 Windows 用例均通过。生产仿真7/7作业成功不等同指标达标。

- CW 单目标：1296次仅1次出现超差锁定；35/40 dB-Hz 全Locked最差RMSE 0.9322 Hz；15 dB-Hz/25 WPM正确锁定17/16/18（0/250/1000ms，各24次），P95仍4850ms。生产多目标同时到达168/216曾正确、120次超差、全窗20.6695Hz；先建立214/216、17次超差、全窗10.1768Hz。包络实验169/216、120次超差、20.7253Hz；先建立214/216、17次超差、10.2034Hz。微小收益且误差略升，保留实验、不启用默认。
- FM 常规156/288、0超差、17.3735Hz；宽偏96/192、0超差、195.9031Hz；多尺度实验与生产统计一致，尚无证据支持启用。缺失目标48次、三组纯噪声均无误锁/写入。
- CW 1000ms CAT、40dB-Hz/25WPM，硬件全窗理论RMSE 10.5143Hz，软件补偿模型2.3250Hz（77.9%下降）；0ms CAT时基本持平，个别弱信号组略退化。真实硬件延迟、软件滤波后NCO、音质仍须分别验证。Quinn 二阶在500ms已捕获窄通道25/40dB-Hz的全样本RMSE为0.218/0.077Hz，原对数抛物线0.481/0.410Hz；15dB-Hz分别19.47/19.69Hz，FLL/PLL有限覆盖仅74/288。不能直接替换生产Hann窗估计器或承诺弱信号首次捕获改善。
- LibriSpeech 独立测试128次，Classical/Learned均0正确接受，VoicedFallback 2正确/2错误，ModuloConsensus 1正确/3错误。无导频SSB相对跟踪仍未达标，不启用实验方案。

本轮修复：新增设置的英文显示名/描述及回归断言；将WASAPI同步COM操作由阻塞线程池Task改为专属MTA线程及启动事件，桌面/共享IF可在设备中断后重新打开原端点、首包标记断流，Station保留既有故障结束语义；拆分PCM追加、AF逐块处理与IF解调职责，合并算法参数，去除新增null-forgiving等14项告警的对应触发结构；不修改aislop基线及原验收阈值。重新连接尚无实机证据。原生产DSP数学逻辑、实验默认值、FT4与TX AFC保持。新提交必须重跑CI，未宣称通过。

## Burst Acquisition：短突发 P0–P2 集中迭代

新策略 `Burst` 追加到原 preset 枚举（不重排既有数值、不改变旧配置），桌面与 Station 通过原 preset 入口使用。旧 Adaptive 保留为对照，CW/FT4/TX AFC 原语义不改。新调度最小2200样本、CW/pilot 25ms和FM/speech 50ms；先运行短窗，再按原Adaptive最小孔径和周期交织正式观测。CW复用1024/2048/4096复数窗和CFAR/邻峰检查；FM 1024/2048 FFT、DDC及鉴频、频谱对称联合候选；SSB活动检测和3072样本谐波拟合，仅输出统计候选或有共同基频/时间坐标支持的相对差。相对分支需要明确启用SSB relative，未知绝对载波不写CAT。短窗结果带独立BurstKind（IPC新字段17，原编号不动），不标记absolute/relative confirmed，不增加CAT确认票数；软件内环在显式启用的模拟共享IF→AF上使用可过期的剩余修正，已建立跟踪优先，PTT/混合CAT孔径/歧义撤销候选；已观测的突发结束后不以长窗旧能量作为新确认，未能短窗检测的弱信号仍走原长窗。旧客户端不会把候选误读为绝对参考。NCO移到软件信道滤波前，保留数字旁路与原始IF，物理IF滤波外的信号仍无法恢复。模型不宣称能撤回已经交给硬件执行的CAT命令。当前共享IF软件校正只在Desktop已有IF→AF输出接线生效，Station有短窗估计及CAT确认，但无对应模拟AF内环输出路径。

新矩阵：150/300/500/1000/2000/3000ms，0/100/250/500/1000ms CAT，CW/FM/SSB语音/pilot，3强度、双极性、±40/±500Hz初始残差（语音只相对漂移）、随机onset和CW键控相位、噪声/邻道/缺失目标；同种子Adaptive/Burst配对，按20个job分片，真实LibriSpeech说话人短句独立对照。输出时延分位数及覆盖、全体有效接收比例、软件与CAT错误、结束后写频、处理CPU时间及无AFC基线。软件补偿统计是因果频率分配模型，另有Windows滤波前NCO波形、数字旁路、候选过期、PTT、SSB非绝对参考回归。150ms突发能否有效捕获由结果决定，不承诺所有信噪比；现有稳态矩阵及aislop仍运行，未降低阈值。真实硬件CAT/IF延迟、AF听感、实时CPU负载和新Burst算法收益待CI及实机验证。所有P0–P2代码和测试入口集中提交后才触发CI。

补充：Burst 独立复用索引式滚动DDC，CW的4个独立1024样本短窗非相干积分沿用既有gamma-tail判据（稳态2048默认不改）；网页新增Burst选项，旧配置/默认策略保持原值。宽偏压测对CW仍遵守原明确选定的±55Hz目标身份搜索，未假定强邻道可唯一辨识。短窗初步证据、可撤销软件音频校正与CAT确认分别计时，短窗未检测不永久阻止后续弱信号长窗捕获。

## d84de04验收及快速/精确时序隔离修复

全部16项workflow成功（含27项AFC仿真job、20个Burst分片、aislop），Windows 2099/2099。250ms CAT时，150–500ms有效接收比例：CW 36.8147→45.4363%，FM 79.2478→83.4866%，导频31.8538→46.7979%；全168次CW正确估计84→102但超差CAT写频0→4（全部5延迟合计3→20），FM正确估计96→101但实际正确CAT调谐覆盖38→36；真实语音96次正确相对估计3→23，实际有效比例49.5354→49.6703%，收益有限。现有Burst不满足替换Adaptive的非退化要求。

源码原因：原Burst首个短窗抢占首个精确窗，改变精确测量历元；同时快速证据调用BeginObservation、更新lastProcess，使后续长窗的真实测量中心可能被误判为旧数据；强制重写WindowEndUtc及短窗absence veto也会改变原精确路径。修复采用精确窗优先（原最小孔径及周期），快速窗只在空闲时隙运行，独立epoch/generation检查且不触及已确认状态。移除短窗对正式观测的改写/否决；短窗候选自身仍会过期。结束后CAT首次写入仍需独立研究，不能以短窗信号缺失否决已经验证的弱信号精确观测。新增精确观测序列/控制状态等价测试，覆盖四种模式、混合CAT坐标及迟到长孔径。原预设保留，未验收前不删除；后续收敛将保留Adaptive精确核心、移除旧独立重复路径及用户可见历史预设，保持旧配置和IPC兼容映射。

新增严格CI门槛：每个短突发配对场景比较完整CAT请求（样本位置、目标Hz）序列，差异直接令job失败，而非只比较汇总；快速回调不调用CAT写入/确认watchdog，Desktop仅刷新软件补偿，Station保持独立周期Apply。四种模式双极性逐观测比对、迟到精确中心回归。实际线程调度/设备负载不属于确定性等价测试，需另外测量。

## 生产路径收敛与TX CW回波迁移

基线d5a8a5e：27/27生产和短突发仿真job、真实语音配对、Compile Check及aislop通过，完整集成包唯一失败为IcomScopeToolbarLayoutTests 1200px/200%DPI WinForms surrogate在10s内未完成（2107/2108），不判为AFC缺陷。将该非性能基准的fixture完成超时调整至30s，保留所有布局断言；需复验，不声称已修复实际渲染性能。

统一生产入口AnalyzeProduction/ForProduction供Desktop、共享IF、远端客户端及Station；Adaptive默认即原已验收Burst策略，Fast 25ms短窗调度，Sensitive优先较长的短窗证据，三者精确估计孔径/周期不变。旧Balanced/Burst兼容读取并迁移Adaptive，枚举序号不变；PropertyGrid、Station客户端、Web只显示三个正式策略。原Analyze/For保留为独立回归参考，旧独立捕获策略不再由实时采集调用，尚未物理删除参考代码（避免抹除已验证的比较基准）。SSB pilot精确EstimateTone仍是已验收算法，不应作为旧路径删除。未降低CAT门槛。

TX CW取消preserveLegacyTone运行时旁路，使用同一快速/精确核心；回波测量上下文不使用RX预测提示，保留独立操作员选定目标、PTT读回历元、整孔径位于发射之后、发射前同频载波排除、固定TX实际读回和现有EchoCalibrationMath、手动确认、结束发射后应用。短窗只显示候选，不提供TX校准授权。FT4/WSJT-X仍按自身消息/时隙/实际PTT及解码频率识别，不能用CW峰值代替。未增加FM/SSB语音的自主TX校准。新增真实生产入口24种模式/极性/策略逐观测等价和全部短突发/语料四方配对（参考、Adaptive、Fast、Sensitive），每场景严格CAT序列等价；新增旧配置迁移、数字旁路及TX选定单音/预键孔径回归。未实机测量。发布须以新HEAD完整CI、aislop、集成包及release gate为准。

修复后d5a8a5e的250ms CAT同种子结果：CW 84→98/168正确估计，超差写频0→0，正确硬件56→56，150–500ms有效36.8147→45.5357%；FM 96→101/168正确，正确硬件38→38、超差0→0，短突发79.2478→83.4866%；导频79→87/168、正确硬件47→47、超差20→20、短突发31.8538→46.7979%。无导频合成SSB全窗46.1359→48.9071%，真实语音仍须按其独立结果判断。基线正式CAT序列等价不意味着所有场景无错误软件补偿或稳态弱信号指标达标。准备v.2.0.2：Directory.Build.props唯一版本源、rc-request新标签、双语release notes/changelog及版本驱动的Station/Integrated ZIP artifact名，发布仅在master不可变源及既有完整release gate后发生。保持旧v.2.0.1资产，不提前创建tag或发布。
