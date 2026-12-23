using MathNet.Numerics;
using Serilog;
using SkyRoof.CW;
using SkyRoof.IF;
using VE3NEA;

namespace SkyRoof;

// Owns the standalone device lifetime, independently of the form's docking
// and window lifetime. Remote workspaces use IStationClient instead.
internal sealed partial class LegacyStationRuntime
{
    private readonly StationRuntimeState ctx;
    private readonly LegacyRuntimeBindings bindings;
    internal LegacyStationRuntime(StationRuntimeState ctx, LegacyRuntimeBindings bindings)
    {
        this.ctx = ctx;
        this.bindings = bindings;
        ctx.PlaybackAudio = RoutePlaybackAudio;
        ctx.PlaybackIq = RoutePlaybackIq;
    }
    internal void ApplyEmbeddedSkyCatSettings()
    {
        var settings = ctx.Settings.Cat;
        if (settings.Embedded.Enabled || settings.RxCat.Enabled || settings.TxCat.Enabled)
            settings.RadioReleaseRequested = false;
        var cat = settings.Embedded;
        if (!cat.Enabled || !cat.NativeWlan)
        {
            EmbeddedSkyCat.Apply(cat);
            if (ctx.DirectLanMediaOwner?.Capture?.ExternalCatPipeName != null)
                ctx.DirectLanMediaOwner.ReconfigureIfActive();
            return;
        }

        var lan = ctx.Settings.IcomLanSpectrum;
        if (cat.Validate() != null || lan.RadioModel != IcomScopeRadioModel.Ic705 ||
            lan.Source != IcomLanSpectrumSource.DirectLan ||
            string.IsNullOrWhiteSpace(lan.RadioAddress) ||
            string.IsNullOrWhiteSpace(lan.DirectLanUsername) ||
            string.IsNullOrEmpty(lan.DirectLanPassword))
        {
            Log.Warning("IC-705 native WLAN requires a matching Direct LAN profile and network credentials.");
            EmbeddedSkyCat.Apply(cat);
            if (ctx.DirectLanMediaOwner?.Capture?.ExternalCatPipeName != null)
                ctx.DirectLanMediaOwner.Stop();
            return;
        }

        ctx.DirectLanMediaOwner ??= new IcomDirectLanMediaOwner(ctx, () => false);
        ctx.DirectLanMediaOwner.GetOrStart();
        EmbeddedSkyCat.Apply(cat, ctx.DirectLanMediaOwner.CatPipeName,
            ctx.Settings.IcomDirectLan.Transmit.Enabled && ctx.Settings.IcomDirectLan.Transmit.AutoSelectLanModInput);
    }
    internal EmbeddedSkyCatHost EmbeddedSkyCat { get; } = new();

    internal void Start(Action applyAudio, Action applyOutput, Action applyIfAf,
        Action applyKiss, Action applyGain)
    {
        applyAudio();
        ctx.CwAudio = new CwAudioSourceController(ctx);
        ctx.CwAudio.ApplySettings();
        ctx.CwReceiveWorker = new CwReceiveWorker(ctx.CwAudio.Ingress,
            new CwReceiveWorkerOptions { DecoderMode = ctx.Settings.CwConsole.DecoderMode });
        ctx.CwReceiveWorker.Start();
        ctx.CwTransmit = new CwTransmitController(ctx.Settings.CwConsole, new CwOperatorTransmitInterlock());
        applyOutput();
        ctx.IfAf = new IfAfService();
        ctx.IfAf.CleanDemodulatedAfAvailable += (_, samples) =>
        {
            if (ctx.UsesNetworkIf) ctx.PublishNativeLanAf(samples);
        };
        applyIfAf();
        applyKiss();
        ctx.CatControl.ApplySettings();
        applyGain();
        bindings.ApplyRotatorSettings();
        ctx.PttHotkey = new PttHotkeyController(ctx, bindings.Post, bindings.SetPtt, bindings.ReleasePtt);
    }

    internal async Task ShutdownRadioAsync()
    {
        if (ctx.Slicer is not null) ctx.Slicer.Enabled = false;
        ctx.AutoSelector.Shutdown();
        ctx.PttHotkey?.Dispose();
        ctx.PttHotkey = null;
        var cw = ctx.CwTransmit;
        ctx.CwTransmit = null;
        if (cw is not null)
        {
            try { await cw.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (Exception error) { Log.Warning(error, "CW STOP timed out during asynchronous shutdown"); }
        }
        try { await Task.Run(() => ctx.CatControl.Shutdown()).WaitAsync(TimeSpan.FromSeconds(6)); }
        catch (Exception error)
        { Log.Error(error, "CAT shutdown timed out: verify actual radio PTT; SkyCAT child will attempt owner cleanup"); }
    }

    internal void StopDirectMedia()
    {
        ctx.DirectLanMediaOwner?.Dispose();
        ctx.DirectLanMediaOwner = null;
    }

    internal void DisposeMedia()
    {
        ctx.CwReceiveWorker?.Dispose();
        ctx.CwReceiveWorker = null;
        ctx.CwAudio?.Dispose();
        ctx.CwAudio = null;
        ctx.IfAf?.Dispose();
        ctx.IfAf = null;
        StopSdr();
        DestroyWidebandSpectrum();
        ctx.Slicer?.Dispose();
        ctx.SpeakerSoundcard.Dispose();
        ctx.AudioVacSoundcard?.Dispose();
        ctx.IqVacSoundcard?.Dispose();
        ctx.KissServer.Dispose();
        Fft<Complex32>.SaveWisdom();
    }
}
