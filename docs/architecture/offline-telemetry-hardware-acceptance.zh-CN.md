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
