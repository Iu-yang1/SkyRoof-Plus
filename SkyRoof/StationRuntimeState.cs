using MathNet.Numerics;
using VE3NEA;
using SkyRoof.CW;
using SkyRoof.IF;

namespace SkyRoof;

// Standalone station-owned state. No forms, panels or controls belong here.
public sealed class StationRuntimeState
{
    // data
    public Settings Settings = new();
    public SatnogsDb SatnogsDb;
    public GroupSatellitePasses GroupPasses;
    public HamSatellitePasses HamPasses;
    public SdrSatellitePasses SdrPasses;
    public AmsatStatusLoader AmsatStatusLoader = new();
    public LoggerInterface LoggerInterface;

    // devices
    public SoapySdrDevice? Sdr;
    public Slicer? Slicer;
    public CatControl CatControl = new();
    internal PttHotkeyController? PttHotkey;
    public CwAudioSourceController? CwAudio;
    public IfAfService? IfAf;
    internal IcomDirectLanMediaOwner? DirectLanMediaOwner;
    internal bool UsesNetworkIf => Settings.IfAf.Enabled && Settings.IfAf.InputSource == IfAfInputSource.AuthenticatedLanIf;
    internal static bool NativeAfConfigured(Settings settings) =>
        settings.IcomLanSpectrum.Source == IcomLanSpectrumSource.DirectLan &&
        settings.IcomDirectLan.Receive.Enabled &&
        !(settings.IfAf.Enabled && settings.IfAf.InputSource == IfAfInputSource.AuthenticatedLanIf);
    internal void EnsureNativeLanAf()
    {
        if (Settings.Cat.RadioReleased && Settings.Cat.Embedded.NativeWlan)
            throw new InvalidOperationException("Shared SkyCAT radio released; re-enable CAT before using native LAN audio.");
        if (!NativeAfConfigured(Settings))
            throw new InvalidOperationException("Enable Direct LAN receive AF; for network IF select the IF->AF source.");
        (DirectLanMediaOwner ??= new IcomDirectLanMediaOwner(this, () => false)).GetOrStart();
    }

    internal event Action<DataEventArgs<float>, bool>? NativeLanAfAvailable;
    internal void PublishNativeLanAf(DataEventArgs<float> samples, bool discontinuity = false) =>
        NativeLanAfAvailable?.Invoke(samples, discontinuity);
    public CwReceiveWorker? CwReceiveWorker;
    public CwTransmitController? CwTransmit;
    internal Func<bool>? LegacyDigitalAudioActive;
    internal bool OtherAudioTxActive => CwTransmit?.TxCatWritesFrozen == true || LegacyDigitalAudioActive?.Invoke() == true;

    // soundcards
    public readonly OutputSoundcard<float> SpeakerSoundcard = new();
    public readonly OutputSoundcard<float> AudioVacSoundcard = new();
    public readonly OutputSoundcard<Complex32> IqVacSoundcard = new();
    public readonly Announcer Announcer = new();
    public readonly AutoSelector AutoSelector;
    public UdpStreamSender UdpStreamSender = new();
    public readonly KissServer KissServer = new();

    public StationRuntimeState()
    {
        AutoSelector = new(this);
        CatControl.ctx = this;
        Announcer.ctx = this;
        UdpStreamSender.ctx = this;
    }

    internal Func<RecordingSelection> RecordingSelectionProvider = () => new(null, null, null, "", null);
    internal Action<float[], int, int>? PlaybackAudio;
    internal Action<Complex32[], int, int>? PlaybackIq;
}
