using MathNet.Numerics;
using VE3NEA;

namespace SkyRoof;

internal sealed partial class LegacyStationRuntime
{
    internal void StartSdr(Action applyRfGain, Action configureWaterfall,
        EventHandler stateChanged, Action<DataEventArgs<Complex32>> wideband)
    {
        var properties = ctx.Settings.Sdr.Devices.FirstOrDefault(d => d.Name == ctx.Settings.Sdr.SelectedDeviceName);
        ctx.Sdr = properties == null ? null : new(properties);
        if (ctx.Sdr == null) return;
        ctx.Sdr.StateChanged += stateChanged;
        ctx.Sdr.DataAvailable += (_, e) =>
        {
            wideband(e);
            ctx.Slicer?.StartProcessing(e);
        };
        applyRfGain();
        configureWaterfall();
        ConfigureSlicer();
        if (ctx.Settings.Sdr.Enabled) ctx.Sdr.Enabled = true;
    }

    internal void StopSdr()
    {
        ctx.Sdr?.Dispose();
        ctx.Sdr = null;
    }

    private void ConfigureSlicer()
    {
      if (ctx.Slicer != null) ctx.Slicer?.Dispose();

      var rate = ctx.Sdr.Info.SampleRate;
      var mode = ctx.FrequencyControl.RadioLink.DownlinkMode;
      ctx.Slicer = new Slicer(rate, 0, mode);
      ctx.Slicer.AudioDataAvailable += Slicer_AudioDataAvailable;
      ctx.Slicer.IqDataAvailable += Slicer_IqDataAvailable;
      ctx.Slicer.Squelch.Enabled = ctx.Settings.Audio.Squelch;
    }

    private void Slicer_IqDataAvailable(object? sender, DataEventArgs<Complex32> e)
    {
      // Headless pass recorder must continue receiving live IQ while the
      // user plays back an unrelated manual recording.
      ctx.AutoSelector.AddIqSamples(e);
      if (ctx.RecorderPanel?.isPlayingBack == true) return;

      ApplyIqOutputStreamGainAndRoute(e.Data, e.Count);
      ctx.RecorderPanel?.AddIqSamples(e);
      ctx.TelemetryPanel?.ProcessSamples(e);
    }

    private void Slicer_AudioDataAvailable(object? sender, DataEventArgs<float> e)
    {
      ctx.Ft4ConsolePanel?.AddSamplesFromSdr(e);
      ctx.CwAudio?.AddSamplesFromSdr(e);

      // Always deliver *raw* Slicer PCM to headless recording, independent
      // of the playback transport and output stream volume settings.
      ctx.AutoSelector.AddAudioSamples(e);
      if (ctx.RecorderPanel?.isPlayingBack == true) return;

      ctx.SpeakerSoundcard.AddSamples(e.Data, 0, e.Count);
      ctx.RecorderPanel?.AddAudioSamples(e);
      ApplyAudioOutputStreamGainAndRoute(e.Data, e.Count);
    }

    private void ApplyAudioOutputStreamGainAndRoute(float[] data, int count)
    {
      if (!ctx.Settings.OutputStream.Enabled || count <= 0) return;
      float gain = Dsp.FromDb2(ctx.Settings.OutputStream.Gain);
      var streamData = new float[count];
      for (int i = 0; i < count; i++) streamData[i] = data[i] * gain;

      if (ctx.Settings.OutputStream.Type == DataStreamType.AudioToVac)
        ctx.AudioVacSoundcard.AddSamples(streamData, 0, count);
      else if (ctx.Settings.OutputStream.Type == DataStreamType.AudioToUdp)
        ctx.UdpStreamSender.Send(streamData, count);
    }

    private void ApplyIqOutputStreamGainAndRoute(Complex32[] data, int count)
    {
      if (!ctx.Settings.OutputStream.Enabled || count <= 0) return;
      float gain = Dsp.FromDb2(ctx.Settings.OutputStream.Gain);
      var streamData = new Complex32[count];
      for (int i = 0; i < count; i++) streamData[i] = data[i] * gain;

      if (ctx.Settings.OutputStream.Type == DataStreamType.IqToVac)
        ctx.IqVacSoundcard.AddSamples(streamData, 0, count);
      else if (ctx.Settings.OutputStream.Type == DataStreamType.IqToUdp)
        ctx.UdpStreamSender.Send(streamData, count);
    }

    internal void RoutePlaybackAudio(float[] data, int offset, int count)
    {
      if (count <= 0) return;

      ctx.SpeakerSoundcard.AddSamples(data, offset, count);

      // Routing applies its own gain to a detached stream buffer.
      float[] streamData = new float[count];
      Array.Copy(data, offset, streamData, 0, count);
      ApplyAudioOutputStreamGainAndRoute(streamData, count);
    }

    internal void RoutePlaybackIq(Complex32[] data, int offset, int count)
    {
      if (count <= 0) return;

      Complex32[] streamData = new Complex32[count];
      Array.Copy(data, offset, streamData, 0, count);
      ctx.TelemetryPanel?.ProcessReplaySamples(new DataEventArgs<Complex32>
      {
        Data = streamData, Count = count, Utc = DateTime.UtcNow
      });
      ApplyIqOutputStreamGainAndRoute(streamData, count);
    }


}
