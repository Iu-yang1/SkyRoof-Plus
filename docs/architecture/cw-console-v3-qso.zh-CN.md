# CW Console V3 QSO 工作流 P0–P2

固定 QSO 上下文条：CALL、RST TX/RX、QSO STEP、Prepare、Log、New QSO。下方左侧 RX 全文/时间线，右侧发送草稿、实际 TX 状态、WPM 与 2×4 宏。布局不重新排序，沿用整体缩放。Use Call 只填 CALL；不自动发射/调谐。默认 S&P Call，可选 CQ。Prepare 仅生成消息，操作者通过 Send/Ctrl+Enter 明确提交；成功交付键控器后才更新建议步骤，步骤可人工选择/重发。ACK 不是 RF 完成，不自动记日志。宏模板最多128字符，展开仍严格30字符；缺变量/无效字符/超长不截断。历史文字与实际已确认 TX 提交事件分开，绝不声称实际逐字符RF确认。日志复用原QsoEntryPanel，明确复核后由用户原Log动作保存，原有ADIF/Logger接口不重复实现。

Tune RX 首轮只支持已知正频轴的原生 SDR CW Slicer（600Hz pitch，350–850Hz通带），新鲜已确认非歧义信号，经主频控RIT路径而非第二套CAT；不写TX基准。原生外部AF/CW-R、RS-BA1、未对齐AFC软件频移不能直接反演RF，暂不启用这类调谐。原生SDR仍需实机验证采样时延/多普勒和调谐反馈；仅报告请求，不冒充硬件确认。

P0 Desktop 呼号/RST/变量宏；P1 显式辅助ESM、活动时间线、现有QSO日志复核；P2 原生SDR Tune RX和Web交互对齐。Web 独立身份、权限及设备链路不变；缺少等价的CW QSO日志与AF/RF坐标接口时明确显示边界。先通过代码审查、Windows、Web/IPC和集成构建，再合并。实机未验收。

Web：Digital 面板中统一 CW QSO 上下文、选台/已确认呼号、显式Prepare/Send、宏模板、2×4宏键、WPM编辑与回读、STOP请求与回读确认、活动时间线；Web已存在的HTTP发射为长请求，取消请求只是STOP意图，需新鲜IDLE/TX=0读回确认。当前不虚构服务端CW日志写入或AF/RF映射接口，Web只提供待复核草稿，未写日志。Desktop日志复核保存首次键控接受时的卫星/波段/UTC，而不是用后来切换的卫星覆盖；Tune RX检查观测前的模型锚点并只进行RIT请求。原生SDR调谐仍需实机证明。

验收增补：原生 CW pitch 双向频差、同坐标历史锚点变化、NaN、陈旧观测的纯逻辑回归；Web实际 Node 测试与 Desktop模板向量一致，检查展开长度及显式ESM。已查明StationDeviceService.SendCw正常返回watchdog-elapsed，interrupted不得推进建议步骤；正常返回只代表键控生命周期结果而非逐字符RF确认。Web速度读回保留请求期间的新编辑。未修改任何后端发射接口与租约。
