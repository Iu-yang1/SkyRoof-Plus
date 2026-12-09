# SkyRoof Plus 离线遥测实机验收指南

目标：v.2.0.4 开发候选，PR #264；下载当前提交对应 Actions artifact，勿混用不同提交的 Desktop、Station/DSP/Host。

## 1. 环境与构建

- Windows x64，既有 .NET 10 运行环境及 SkyRoof 配套 native 依赖。
- Compile Check 的 `SkyRoof-Remote-Desktop-preview-win-x64` 为桌面预览；Integrated Multi-Process Package 的 Station ZIP / unsigned installer 为远程服务预览。仅在该提交构建通过后使用。
- 先解压到独立目录，备份已有配置、日志与遥测归档。测试前记录 commit SHA、版本、运行模式和录制元数据。不要覆盖 v.2.0.3 的已发布安装包。
- View / Offline Telemetry（离线遥测解码）进入独立工作台。Standalone 直接打开本地录制；Station/Remote Desktop/Web 使用台站录制库或分块导入。

## 2. 实机验收用例

| ID | 操作 | 预期 |
| --- | --- | --- |
| R01 | 导入已知 UNNE-1B 的 IQ WAV / raw CF32，选择实际转发器，正确 Fs、偏移 | 频谱位置、时长正确，CRC 有效帧和已知通联时接收结果相符 |
| R02 | 同一段使用 MAX、1x、4x，暂停/恢复、再解码 | 完整解码有效帧一致；暂停不推进；每次独立 Attempt |
| R03 | 选取有效突发的前后区间，缩放/点击频谱调谐 | 区间与频偏实际作用于 DSP；无误标 UTC |
| R04 | 载频已知的录制，开启 AFC，搜索 ±500~1500 Hz 并同关闭对比 | attempt.json 保存 AFC report、实际频率轨迹；无信号不宣称 CRC/锁定 |
| R05 | 录制历史 TLE、UTC、台站坐标、中心频率，选择历史补偿 | 轨迹方向与原瀑布一致；已补偿录制明确设置 alreadyDopplerCorrected |
| R06 | 导入 SigMF 数据和对应 meta，或 48 kS/s 12 kHz Real IF WAV | 格式、时长、频率和元数据正确；不得误作立体声 IQ |
| R07 | 导入多个连续文件，设置 continuousWithPrevious；再加入间断/异采样率文件 | 连续链保持解码状态，断续段独立 Attempt，同一 Session |
| R08 | 输入 -800,0,800 Hz 批量频偏扫描 | 三个独立尝试、各自结果及共享读缓存统计；任一暂停不锁死其他 |
| R09 | 两个以上 ARICA-2 录制分别解码，选择已完成源尝试并联合恢复 | 同一图像有重叠证据才关联，冲突保留，原始归档不变 |
| R10 | UNNE-1B Type 15 / SSTV 实录 | 媒体文件实际可播放/打开，未验证帧不标 CRC OK |
| R11 | Station、Remote Desktop、Web、Standalone 分别运行 | 任务与媒体可访问，独立设置不影响实时选星 |
| R12 | 解码期间继续 IC-9700 实时接收及旋转器跟踪 | 不产生离线 PTT/CAT/rotator 控制；记录实时 drop/epoch/延迟与 CPU |
| R13 | 实际 ≥1 GiB 录制，MAX 与并行信道 | 完成或可取消，内存不随文件大小线性增长，记录实际倍速/峰值工作集 |

## 3. 实际吞吐测量（Station DSP）

在 PowerShell 中创建 `request.json`（示例为已知 UNNE-1B 50 kS/s CF32；偏移须依据你的文件修改）：

```json
{"input":{"format":"cf32","sampleRate":50000},"profile":{"enabled":true,"noradId":101101,"satellite":"UNNE-1B","modulation":"FSK","framing":"HADES","baud":200,"deviationHz":820,"decoderProtocol":"unne1b","input":"iq-cf32","decodeMedia":true},"offsetHz":-5289}
```

```powershell
dotnet .\Dsp\SkyRoof.Remote.Dsp.dll --telemetry-replay-benchmark .\request.json D:\recordings\pass.iq D:\replay-bench
```

使用真正的采样率/实际偏移、WAV 可使用 format=wave；历史轨迹需使用 Station 已冻结的 request.json。该命令不启动实时收发链。结果包含 benchmark.json 及解码归档；48 kS/s 的初始目标 10× 是验收目标，不是已测性能。与实时接收并行时另行测量任务管理器及接收日志中的 drop。

## 4. 回传记录

请保留：当前构建 SHA、四端运行形态、录制格式/Fs/中心/UTC、attempt.json、frames.jsonl、products.jsonl、benchmark.json（如有）、截图/错误日志以及实时接收 drop/epoch 对照。ARICA-2 恢复应同时保留联合恢复源列表。无可信 UTC 时保持未知，不使用文件修改时间替代。

当前实现的限制：离线 AFC 是频谱估计不是协议级锁定；共享缓存滞后时允许读盘；不连续/异采样率段分为同一 Session 的独立尝试；历史 TLE 需操作者提供对应历元，不自动获取历史 OMM/OEM；尚未证明 1 GiB 实录性能或实时并行零丢帧。测试候选不等于正式发布。


## 5. SDRangel 风格工作台（UI 重构）

设计参考：https://github.com/f4exb/sdrangel/blob/master/plugins/samplesource/fileinput/readme.md 与 https://github.com/f4exb/sdrangel/blob/master/sdrgui/gui/spectrum.md 。借鉴固定回放控制和时间轴、频谱主视图，不复制设备控制或实时发射逻辑。

常规流程：打开 IQ 录制 → 自动检查文件头及可用元数据 → 确认卫星/协议 → 点击峰值频谱或瀑布图调谐 → 开始解码 → 查看遥测结果。文件名匹配仅推荐预设；元数据有多卫星/多个转发器时不自动选第一项。Raw IQ 需先确认格式和采样率。Web 可以同时选择一个数据文件和元数据 sidecar。

- 固定顶部回放区：开始解码、暂停、恢复、停止、取消当前导入/扫描、下次任务速度、实际进度、起止时间、拖动起点。拖动起点修改下一 Attempt 的范围，不冒充正在运行任务的即时 seek。
- 信号页：峰值频谱与瀑布、中心频偏/带宽/AFC、可用时实际解码位置叠加。导入后先扫描最多 2,000,000 个复样本，显式扫描选定区间才计算完整瀑布；预览时间范围可见。
- 结果页：时间、帧协议、CRC 状态、SNR、CFO、字节数及解析字段；媒体导出、历史与原始归档。
- 高级页：录制格式、sidecar、IQ 修正、结构化协议编辑与可选 JSON 配置；分析工具页：批量、分段与联合恢复。现阶段高级轨迹/分段 manifest 和联合恢复仍保留 JSON/ID 输入。
- 实机专项：打开旧截图中的 UNNE-1B IQ WAV，确认未手动搜索目录时不会被 UOSAT 2 覆盖；点击实际信号调谐，开始按钮在四个页签均可见；切换语言、缩小浮动面板、暂停/恢复、结果页选帧。确认选择下一次速度或区间不会偷偷改变正在运行的冻结任务。

Windows UI smoke 校验固定按钮不在 TabPage 内、主信号页无多行 JSON、结果表列和双语；Chromium 专项使用模拟 replay API 校验真实 UI 请求、调谐和控制逻辑（真实 DSP/IPC 仍由原 E2E 负责）。最新构建和实际视觉/交互效果待 CI 与实机验收，不将设计示意作为运行截图。


## 6. 文件驱动的一键播放及高级操作收敛

- 自动调谐默认开启。对存在可信、唯一中心频率元数据且已知下行频率的录制优先使用名义差频；否则最多在选定录制的 32 个分布式短窗内进行功率谱候选搜索。采用占用带宽积分、噪声基线及 8 dB 门限；无可信候选保留原偏移，不伪造锁定。实际偏移和依据写入 attempt.json 与 ReplayJob，界面显示实际频偏。手动频偏/点击频谱、历史轨迹、频偏 sweep 均不被自动调谐覆盖。自动频率捕获不是盲协议识别；弱突发可能不落在抽样窗口中，强邻频可能被选中；AFC 仍可按需启用。
- 桌面及 Web 历史多普勒设置改用结构化表单：TLE 文件、载频/中心频率、地面站位置、已补偿标志、步长，以及中心频率轨迹表。显式频率轨迹通过时间/频偏表编辑，不要求 JSON。只在具备可信录制 UTC 和适用历史轨道时执行，不拿当天 TLE 自动代替历史轨道。已有 SkyRoof 旧录制未保存完整历史轨道时不能自动还原，频谱自动调谐仍可使用。
- 多选文件可直接建立分段队列，自动导入 WAV/RF64、配套 SigMF/sidecar；Raw IQ 缺少采样参数时才要求确认。文件列表可调整顺序、删除及编辑 UTC、中心/频偏；相位连续性由显式复选框声明，未知边界默认独立 Attempt。分段会话当前使用同一卫星协议，若元数据明确存在不同卫星需分别解码。不同 raw 采样率需分开导入并确认。不得仅因时间相邻推断相位连续。
- ARICA-2 联合恢复改用已完成历史任务勾选列表，显示卫星、任务时间和状态，不要求 Attempt ID。多文件 ARICA-2 会话默认在两个或更多独立任务完成后自动提交联合恢复；当前由打开的客户端监视组完成状态，关闭客户端后原始任务仍运行，但不会自动提交该派生恢复，重新打开后可手动勾选执行。恢复证据门限及原始归档不变。
- Web 工作台打开时默认最大化 Dockview group，可恢复原布局；修复上一轮 Chromium 实际 trace 显示的过小分组裁剪及指针事件被控制条截获问题。不是用 force click 绕过测试。
- 专项新增自动调谐合成信号/极性/无信号回退回归、四进程实际 applied offset 与归档验证、Web 自动调谐默认状态和结构化高级控制检查。上一轮 df7899c Windows Compile Check 与 E2E 已通过，Web build/Recorded IQ/Foundation 已通过，浏览器因布局裁剪失败、aislop 报复杂度；本轮修复后仍须新 CI 验收。
- 实机优先操作：打开原 UNNE-1B IQ WAV，确认卫星推荐并点击开始；检查实际频偏和有效帧，手动点击同一信号重新解码比较；多选 ARICA-2 文件，确认自动联合恢复结果与手动勾选恢复一致。新测试构建未通过前不发布正式版本。


## 6. 一键播放与无 JSON 高级操作验收

正常 IQ WAV / RF64：选择录制文件后自动读取头部、关联可用 sidecar、按元数据或已知文件名推荐解码器，直接点击固定的开始解码按钮。默认自动调谐；有可信录制中心且有协议载频时计算名义频偏，否则跨选定区间抽样扫描，输出频谱候选。自动选择频谱候选不等于确认卫星身份或 CRC 锁定。点击频谱或改变频偏可切换手动调谐。实际应用频偏与估计依据记录于任务状态和 attempt.json。

- Raw IQ 缺少采样率/编码头，须确认参数；没有唯一协议时选择卫星或转发器。不猜测 UTC、中心频率或历史轨道。
- 高级：历史 TLE 文件、站址、载频、录制中心与中心轨迹用结构化表单；手动频率轨迹用时间/频偏表；不需要编辑 JSON。专业协议仍可通过文件导入/导出配置。历史轨道无法从未记录的 IQ 自动恢复；当前无自动历史 OMM/OEM 下载。
- 多选录制文件生成队列，可重排、删除、确认连续边界、编辑必要的录制参数。默认按独立 Attempt 解码，只有明确相位连续才连成同一流。顶部播放键执行整组；暂停、恢复、停止作用于当前组，累计进度按各任务录制时长加权。结果仍可按任务分别查看。
- ARICA-2：完成同组录制后客户端默认尝试联合恢复（至少两条完成的源）；也可从已完成任务多选并点击恢复，无需输入内部 ID。自动恢复由打开的工作台发起，不是关闭程序后独立运行的服务器调度器。
- 新增 UI 检查：主信号/高级/工具页无可编辑的多行 JSON 框；自动调谐默认启用；文件队列和恢复任务有独立选择控件。浏览器检查导入后直接播放的 autoTune 请求，以及手动频谱调谐覆盖、暂停恢复和结构化设置。
- 新增实际 DSP 验收：已有真实 UNNE-1B Type 14 IQ 录制，以零手动频偏、AutoTune=true 运行生产回放，必须得到 CRC 有效且时钟 192124 的已知帧；真实结果由 CI 决定。已有合成信号测试验证候选偏移、共轭、静音回退及四进程状态发布。
- 上一 UI 检查点 df7899c 已通过 17/19 工作流（包含 Windows Compile Check、集成包、真实 IQ、E2E、Foundation、Web）；浏览器交互超时、aislop 复杂度告警尚需最新 CI 验证。此轮拆分 Web 工作台视图、录制/轮询/自动恢复逻辑，AFC 参数归并 options，并修改浏览器入口和断言。未以延长 timeout 代替行为断言。
