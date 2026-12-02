using SkyRoof.IF;

namespace SkyRoof;

internal sealed partial class LegacyStationRuntime
{
    internal void ApplyAudioSettings(Action applyGain)
    {
        ctx.SpeakerSoundcard.SetDeviceId(ctx.Settings.Audio.SpeakerSoundcard);
        applyGain();
        ctx.SpeakerSoundcard.Enabled = ctx.Settings.Audio.SpeakerEnabled;
        if (ctx.Slicer is not null) ctx.Slicer.Squelch.Enabled = ctx.Settings.Audio.Squelch;
        ctx.CwAudio?.ApplySettings();
    }

    internal void ApplyIfAfSettings(IfAfMode mode)
    {
        if (ctx.IfAf is null) return;
        var route = ctx.Settings.IfAf.AudioRoute;
        string? outputId = IfAfSettings.ResolveRenderEndpoint(route,
            ctx.Settings.IfAf.VacRenderDeviceId,
            route == IfAfAudioRoute.AutoSignedCable ? IfAfSignedCableDiscovery.Detect().RenderId : null);
        if (ctx.Settings.IfAf.Enabled && ctx.Settings.OutputStream.Enabled &&
            ctx.Settings.OutputStream.Type == DataStreamType.AudioToVac &&
            ctx.Settings.OutputStream.Vac == outputId)
        {
            ctx.IfAf.Stop();
            throw new InvalidOperationException("IF-AF and SDR Output Stream cannot share one VAC render endpoint.");
        }
        ctx.IfAf.Apply(ctx.Settings.IfAf, mode);
    }

    internal void ApplyKissServerSettings()
    {
        var settings = ctx.Settings.Telemetry.KissServer;
        ctx.KissServer.Stop();
        if (settings.Enabled) ctx.KissServer.Start(settings.Port);
    }

    internal void ApplyOutputStreamSettings()
    {
        var settings = ctx.Settings.OutputStream;
        ctx.AudioVacSoundcard.SetDeviceId(settings.Vac);
        ctx.IqVacSoundcard.SetDeviceId(settings.Vac);
        EnableDisableVac();
    }

    internal void EnableDisableVac()
    {
        var settings = ctx.Settings.OutputStream;
        ctx.AudioVacSoundcard.Enabled = false;
        ctx.IqVacSoundcard.Enabled = settings.Enabled && settings.Type == DataStreamType.IqToVac;
        ctx.AudioVacSoundcard.Enabled = settings.Enabled && settings.Type == DataStreamType.AudioToVac;
        ctx.AudioVacSoundcard.Volume = 1;
        ctx.IqVacSoundcard.Volume = 1;
    }
}
