using System;
using System.ComponentModel;
using NAudio.CoreAudioApi;
using VE3NEA;

namespace SkyRoof
{
  public enum AfcIfSource { WasapiCapture, PlaybackLoopback }

  /// <summary>
  /// RX tracking remains transient; TX AFC controls event-driven updates to
  /// the independently saved transponder echo calibration.
  /// </summary>
  public sealed class AfcSettings
  {
    [Browsable(false)]
    [DisplayName("启用 AFC")]
    [DefaultValue(false)]
    public bool Enabled { get; set; } = false;

    [Browsable(false)]
    public bool TxAfcEnabled { get; set; }

    [DisplayName("WSJT-X 回波 UDP 端口 (0=关闭)")]
    [Description("接收 WSJT-X 自身回波相关的 Status 和 Decode 数据报。在 WSJT-X 的 Reporting 设置中将 UDP 服务器设为 127.0.0.1，并使用此端口。0 表示关闭监听。")]
    [DefaultValue(0)]
    public int WsjtxEchoPort { get; set; }

    [DisplayName("WSJT-X 接收实例 ID (空=发射实例)")]
    [Description("使用独立收发 WSJT-X 实例时填写接收实例的 ID，以关联同一发射时隙的回波。留空时使用发射实例自身的解码事件。")]
    public string WsjtxEchoReceiverId { get; set; } = "";

    [DisplayName("AFC 音频输入 (12 kHz IF)")]
    [Description("选择承载电台 USB 12 kHz IF 的 Windows 录音设备。若其他程序需要该 USB 声卡的 AF 音频，请使用独立输入通道。")]
    [TypeConverter(typeof(InputSoundcardNameConverter))]
    public string? InputDeviceId { get; set; } =
      Soundcard.GetPreferredSoundcardId(DataFlow.Capture, "USB Audio CODEC", "ICOM");

    [DisplayName("IF 录音声道")]
    [Description("选择 IC-9700 USB IF 实际所在声道。默认 Left；若双声道反相或一侧为 AF，不要混合。")]
    [DefaultValue(AudioChannelChoice.Left)]
    public AudioChannelChoice CaptureChannel { get; set; } = AudioChannelChoice.Left;

    [DisplayName("捕获策略（速度 / 灵敏度）")]
    [Description("Adaptive=快速与精确联合；Fast=更密集的短窗调度；Sensitive=优先利用较长的短窗证据。三者共用已验证的精确跟踪与CAT确认算法。")]
    [DefaultValue(AFC.AfcAcquisitionPreset.Adaptive)]
    [TypeConverter(typeof(AfcProductionPresetConverter))]
    public AFC.AfcAcquisitionPreset AcquisitionPreset
    {
      get=>acquisitionPreset;
      set=>acquisitionPreset=AFC.AfcProductionPresets.Normalize(value);
    }
    private AFC.AfcAcquisitionPreset acquisitionPreset=AFC.AfcAcquisitionPreset.Adaptive;

    [DisplayName("AFC 控制等级")]
    [DefaultValue(AFC.AfcControlMode.Assist)]
    public AFC.AfcControlMode Control { get; set; } = AFC.AfcControlMode.Assist;

    [DisplayName("IF 音频来源")]
    [DefaultValue(AfcIfSource.WasapiCapture)]
    public AfcIfSource InputSource { get; set; } = AfcIfSource.WasapiCapture;

    [DisplayName("远程 IF 播放回环设备")]
    [Description("选择承载远程 12 kHz IF 的播放或虚拟扬声器端点，不可选择仅有解调 AF 的输出。")]
    [TypeConverter(typeof(OutputSoundcardNameConverter))]
    public string? LoopbackDeviceId { get; set; }

    [DisplayName("IF 参考频率 (Hz)")]
    [DefaultValue(12000.0)]
    public double IfReferenceHz { get; set; } = 12000;

    [DisplayName("RF/IF 频率方向 (0=自动，±1=手动)")]
    [Description("0=根据模式推定并使用独立 AFC CAT/IF 读回修正方向；遇到发散时有界回退、重新捕获，不再锁死 Fault。±1=人工覆盖，若与读回矛盾则暂停自动积分并提示检查。")]
    [DefaultValue(0)]
    public int RfIfSign { get; set; } = 0;

    [DisplayName("目标搜索 IF 偏移 (Hz)")]
    [Description("CW/导频参考的搜索中心；FM 有独立候选参考。频谱左键选择，右键清除。")]
    [DefaultValue(0.0)]
    public double TargetOffsetHz { get; set; } = 0;

    [Browsable(false)]
    [Description("Optional FM spectrum-click acquisition hint; null allows unrestricted FM search.")]
    public double? FmReferenceCandidateHz { get; set; }

    [DisplayName("希望居中的 IF 偏移 (Hz)")]
    [Description("“居中并锁定”要将所选信号移动到的位置，与目标搜索频率相互独立。")]
    [DefaultValue(0.0)]
    public double DesiredOffsetHz { get; set; } = 0;

    [DisplayName("SSB 相对漂移跟踪")]
    [Description("以当前已调谐语音为参考，仅补偿相对频移；无法确定绝对载波或跨语音间隙的未知频偏。")]
    [DefaultValue(false)]
    public bool SsbRelativeEnabled { get; set; }

    [DisplayName("模拟 IF→AF 软件 AFC 内环")]
    [Description("选中模拟信号时补偿尚未由实际 CAT 读回完成的残差，仅作用于同源 IF→AF 音频，数字宽带输出不变。初次使用建议验证音频和 CAT 时间轴。")]
    [DefaultValue(false)]
    public bool SoftwareIfCorrectionEnabled { get; set; }

    [DisplayName("SSB 导频参考可用")]
    [Description("仅当所选 IF 中存在稳定可识别的 CW/导频时才启用。普通抑制载波 SSB 语音无法提供唯一的绝对 AFC 参考。")]
    [DefaultValue(false)]
    public bool SsbPilotEnabled { get; set; } = false;

    [DisplayName("IF 频谱 REF LEVEL (dB)")]
    [Description("12 kHz IF 频谱/瀑布图的显示参考等级，默认 +15 dB。提高数值使画面更暗，降低数值有助于观察较弱信号；只影响显示，不修改 IF 音频、频偏估计、置信度或 CAT 控制。")]
    [DefaultValue(15.0)]
    public double SpectrumRefLevelDb { get; set; } = 15;

    [DisplayName("AFC 最大修正量 (Hz)")]
    [DefaultValue(2000.0)]
    public double MaxCorrectionHz { get; set; } = 2000;

    [DisplayName("信号丢失后的 AFC 修正策略")]
    [Description("HoldLast（推荐）=保留最后确认的 RX AFC 频偏，卫星轨道多普勒继续运行，不因短暂静音或 QSB 快速归零。GentleRelease=无信号 30 秒后以 10 Hz/s 缓慢回归。人工调谐、切卫星、关闭 AFC 仍会重置修正。")]
    [DefaultValue(AfcSignalLossPolicy.HoldLast)]
    public AfcSignalLossPolicy SignalLossPolicy { get; set; } =
      AfcSignalLossPolicy.HoldLast;

    [DisplayName("FM 写频死区 (Hz)")]
    [DefaultValue(20.0)]
    public double FmDeadbandHz { get; set; } = 20;

    [DisplayName("CW/SSB 写频死区 (Hz)")]
    [DefaultValue(5.0)]
    public double ToneDeadbandHz { get; set; } = 5;

    public override string ToString() => SettingsLanguage.Text("自适应频率跟踪 AFC", "Adaptive frequency control AFC");
  }
}

namespace SkyRoof.AFC
{
  /// <summary>
  /// Initial polarity for conventional high-side 12-kHz IF reception.
  /// This is a nominal mode mapping, NOT an RF/IF hardware calibration.
  /// An inverted IF route can be overridden with RfIfSign = +/-1.
  /// </summary>
  public static class AfcDirectionResolver
  {
    public static int Resolve(int configuredSign, Slicer.Mode receiveMode)
    {
      if (configuredSign is 1 or -1) return configuredSign;
      return receiveMode is Slicer.Mode.LSB or Slicer.Mode.LSB_D ? -1 : 1;
    }
  }
}
