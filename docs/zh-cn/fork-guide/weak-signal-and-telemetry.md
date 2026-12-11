# 弱信号、EME 与卫星数据工作流

[English](../../fork-guide/weak-signal-and-telemetry.md)

## Q65 / EME

独立 Q65 不依赖卫星转发器。配置 CAT、SDR AF/声卡/原生 Icom AF 与准确 UTC，打开 Q65 Console、Wide Graph 和 Astronomical Data。选双方一致且后端支持的周期和子模式，填写 DX Call/Grid、RX/TX AF 和报告。先 Monitor，再使用标准消息、Enable TX、可选 Auto Seq；Halt TX 取消待发或当前发射。AVG 奇偶周期独立，Clear Avg 清除实际平均历史，不与频谱平均混淆。

EME 配置双方网格、变频器 LO 与多普勒模式，核对 Orekit 方向相关光行时、频率比、共同月面窗口及 CAT 实际读回。完整周期解码可能推迟 TX；不宣称已实现时隙内连续基带去啁啾或实测 EME 灵敏度。 [Q65 设计](../../architecture/q65-console-v2.zh-CN.md) · [验收](../../quality/q65-console-v2-acceptance.md).

## AFC

RX AFC V4 使用 Adaptive（默认）、Fast、Sensitive，结合短窗捕获与确认估计。FM、CW 或带参考的 SSB 可用于估计；普通抑制载波语音不能恢复绝对载波。RX 修正为临时补偿；TX 自身回波校准独立确认发射身份，不能以任意频谱峰替代。 [AFC](afc.md) · [V4](../../architecture/rx-afc-v4.zh-CN.md).

## 遥测与回放

按真实信号域选择 SDR IQ、48 kS/s 的 12 kHz 实数 IF 或已解调 AF。原生 AF 可输入遥测与录音；共享 IF 走转换路径。核对 CRC、CFO、SNR；记录原始输入，离线回放时核对采样格式、采样率、协议。回放不是实时 SatNOGS 接收。ARICA-2 支持图像分包恢复、请求及消息业务；Station Desktop/Web 提供支持的原生波形/外部 KISS 双向业务，传统独立桌面支持接收。按公开任务时间使用；命令入队不等于实际 RF 或卫星确认。

[遥测指南](telemetry-if-af.md) · [ARICA-2](../../architecture/arica2-bidirectional-implementation-ledger.md) · [离线解码](../../architecture/offline-telemetry-decoder-v1.zh-CN.md) · [CW](../users_guide/cw_console.md) · [SSTV](sstv-console.md)
