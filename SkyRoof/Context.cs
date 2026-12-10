using MathNet.Numerics;
using VE3NEA;
using SkyRoof.CW;
using SkyRoof.IF;

namespace SkyRoof
{
  public class Context
  {
    // resources
    internal readonly Font AwesomeFont8 = FontAwesomeFactory.Create(8);
    internal readonly Font AwesomeFont14 = FontAwesomeFactory.Create(14);
    internal readonly PaletteManager PaletteManager = new PaletteManager();

    internal StationRuntimeState Runtime { get; }

    public Context() : this(new StationRuntimeState()) { }

    internal Context(StationRuntimeState runtime) => Runtime = runtime;

    // presentation host; no concrete MainForm dependency
    private DesktopPresentationBindings? presentation;
    internal DesktopPresentationBindings? PresentationOrNull => presentation;
    internal DesktopPresentationBindings Presentation =>
      presentation ?? throw new InvalidOperationException("Desktop presentation has not been bound.");
    internal void BindPresentation(DesktopPresentationBindings bindings) => presentation = bindings;
    public SatelliteSelectorWidget SatelliteSelector;
    public FrequencyWidget FrequencyControl;
    public RotatorWidget RotatorControl;
    public SatellitePhotoWidget SatellitePhotoWidget;

    // panels
    public GroupViewPanel? GroupViewPanel;
    public SatelliteDetailsPanel? SatelliteDetailsPanel;
    public PassesPanel? PassesPanel;
    public TimelinePanel? TimelinePanel;
    public SkyViewPanel? SkyViewPanel;
    public EarthViewPanel? EarthViewPanel;
    public FrequencyControlPanel? FrequencyControlPanel;
    public IcomLanSpectrumPanel? IcomLanSpectrumPanel;
    internal OnvifCameraPanel? OnvifCameraPanel;
    public TransmittersPanel? TransmittersPanel;
    public WaterfallPanel? WaterfallPanel;
    public QsoEntryPanel? QsoEntryPanel;
    public Ft4ConsolePanel? Ft4ConsolePanel;
    internal Q65ConsolePanel? Q65ConsolePanel;
    internal Q65WideGraphPanel? Q65WideGraphPanel;
    internal Q65AstronomicalDataPanel? Q65AstronomicalDataPanel;
    public CwConsolePanel? CwConsolePanel;
    public SstvConsolePanel? SstvConsolePanel;
    public RecorderPanel? RecorderPanel;
    public QsoSchedulerPanel? QsoSchedulerPanel;
    public TelemetryPanel? TelemetryPanel;
    public AutoSelectionPanel? AutoSelectionPanel;

    // Presentation facade: existing panels retain their accessors.
    public Settings Settings { get => Runtime.Settings; set => Runtime.Settings = value; }
    public SatnogsDb SatnogsDb { get => Runtime.SatnogsDb; set => Runtime.SatnogsDb = value; }
    public GroupSatellitePasses GroupPasses { get => Runtime.GroupPasses; set => Runtime.GroupPasses = value; }
    public HamSatellitePasses HamPasses { get => Runtime.HamPasses; set => Runtime.HamPasses = value; }
    public SdrSatellitePasses SdrPasses { get => Runtime.SdrPasses; set => Runtime.SdrPasses = value; }
    public AmsatStatusLoader AmsatStatusLoader { get => Runtime.AmsatStatusLoader; set => Runtime.AmsatStatusLoader = value; }
    public LoggerInterface LoggerInterface { get => Runtime.LoggerInterface; set => Runtime.LoggerInterface = value; }
    public SoapySdrDevice? Sdr { get => Runtime.Sdr; set => Runtime.Sdr = value; }
    public Slicer? Slicer { get => Runtime.Slicer; set => Runtime.Slicer = value; }
    public CatControl CatControl { get => Runtime.CatControl; set => Runtime.CatControl = value; }
    internal PttHotkeyController? PttHotkey { get => Runtime.PttHotkey; set => Runtime.PttHotkey = value; }
    public CwAudioSourceController? CwAudio { get => Runtime.CwAudio; set => Runtime.CwAudio = value; }
    public IfAfService? IfAf { get => Runtime.IfAf; set => Runtime.IfAf = value; }
    internal IcomDirectLanMediaOwner? DirectLanMediaOwner { get => Runtime.DirectLanMediaOwner; set => Runtime.DirectLanMediaOwner = value; }
    public CwReceiveWorker? CwReceiveWorker { get => Runtime.CwReceiveWorker; set => Runtime.CwReceiveWorker = value; }
    public CwTransmitController? CwTransmit { get => Runtime.CwTransmit; set => Runtime.CwTransmit = value; }
    public OutputSoundcard<float> SpeakerSoundcard { get => Runtime.SpeakerSoundcard; }
    public OutputSoundcard<float> AudioVacSoundcard { get => Runtime.AudioVacSoundcard; }
    public OutputSoundcard<Complex32> IqVacSoundcard { get => Runtime.IqVacSoundcard; }
    public Announcer Announcer { get => Runtime.Announcer; }
    public AutoSelector AutoSelector { get => Runtime.AutoSelector; }
    public UdpStreamSender UdpStreamSender { get => Runtime.UdpStreamSender; set => Runtime.UdpStreamSender = value; }
    public KissServer KissServer { get => Runtime.KissServer; }

    public void ClosePanels()
    {
      Q65WideGraphPanel?.Close();
      Q65AstronomicalDataPanel?.Close();
      Q65ConsolePanel?.Close();
      Ft4ConsolePanel?.Close();
      CwConsolePanel?.Close();
      SstvConsolePanel?.Close();
      GroupViewPanel?.Close();
      SatelliteDetailsPanel?.Close();
      PassesPanel?.Close();
      TimelinePanel?.Close();
      SkyViewPanel?.Close();
      EarthViewPanel?.Close();
      FrequencyControlPanel?.Close();
      IcomLanSpectrumPanel?.Close();
      OnvifCameraPanel?.Close();
      TransmittersPanel?.Close();
      WaterfallPanel?.Close();
      QsoEntryPanel?.Close();
      RecorderPanel?.Close();
      QsoSchedulerPanel?.Close();
      TelemetryPanel?.Close();
      AutoSelectionPanel?.Close();
    }
  }
}
