using SkyRoof.IF;

namespace SkyRoof
{
  /// <summary>
  /// Owns the Direct LAN control/CI-V/audio session independently of a
  /// DockPanel spectrum window. Closing or pausing the visual scope must
  /// never silently dispose the radio-to-PC / PC-to-radio audio session.
  /// </summary>
  internal sealed class IcomDirectLanMediaOwner : IDisposable
  {
    private readonly StationRuntimeState ctx;
    private readonly Func<bool> recentExternalMeterReadback;
    private IcomLanSpectrumCapture? capture;
    private IcomDirectLanAudioDevices? devices;
    private IcomDirectLanSettings? appliedOptions;
    private ConnectionIdentity? appliedConnection;
    private Task priorAudioShutdown = Task.CompletedTask;
    internal event Action<int, IcomLanLpcmAudioCodec.RxFrame>? RawAudioFrameReceived;
    private IcomMeterSnapshot meters = new();
    private readonly object meterSync = new();
    internal string CatPipeName { get; } = "SkyRoof-Icom705-" + Guid.NewGuid().ToString("N");

    internal IcomDirectLanMediaOwner(Context ctx) : this(ctx.Runtime,
      () => ctx.IcomLanSpectrumPanel?.HasRecentExternalMeterReadback == true) { }

    internal IcomDirectLanMediaOwner(StationRuntimeState ctx, Func<bool> recentExternalMeterReadback)
    {
      this.ctx = ctx;
      this.recentExternalMeterReadback = recentExternalMeterReadback;
    }
    internal IcomLanSpectrumCapture? Capture => capture;
    internal bool IsActive => capture != null;
    internal IcomDirectLanTxAudioStatus TxAudioStatus =>
      capture?.TxAudioStatus ?? new IcomDirectLanTxAudioStatus(
        false, ctx.Settings.IcomDirectLan.Transmit.Enabled, 0, -120, 0);
    internal IcomMeterSnapshot MeterSnapshot
    {
      get { lock (meterSync) return meters; }
    }

    internal static bool PreserveAudioOnScopeStop(
      IcomLanSpectrumSource source, IcomDirectLanSettings settings) =>
      source == IcomLanSpectrumSource.DirectLan &&
      (settings.Receive.Enabled || settings.Transmit.Enabled);

    private sealed record ConnectionIdentity(string Address, int ControlPort, string Username,
      string Password, string ClientName, IcomScopeRadioModel Model, bool FastSweep, string? PipeName);

    internal static bool NativeCatRequested(Settings settings) =>
      settings.Cat.Embedded.Enabled && settings.Cat.Embedded.NativeWlan &&
      settings.IcomLanSpectrum.Source == IcomLanSpectrumSource.DirectLan &&
      settings.IcomLanSpectrum.RadioModel == IcomScopeRadioModel.Ic705;

    internal IcomLanSpectrumCapture GetOrStart()
    {
      bool nativeCat = NativeCatRequested(ctx.Settings);
      string? pipeName = nativeCat ? CatPipeName : null;
      IcomLanSpectrumSettings settings = ctx.Settings.IcomLanSpectrum;
      var identity = new ConnectionIdentity(settings.RadioAddress, settings.DirectLanControlPort,
        settings.DirectLanUsername, settings.DirectLanPassword, settings.DirectLanClientName,
        settings.RadioModel, settings.DirectLanFastSweep, pipeName);
      if (capture != null && appliedConnection == identity) return capture;
      if (capture != null) Stop();

      IcomDirectLanSettings audio = ctx.Settings.IcomDirectLan;
      var current = new IcomLanSpectrumCapture(
        settings.RadioAddress,
        settings.SerialPort,
        useDirectLan: true,
        directLanControlPort: settings.DirectLanControlPort,
        directLanUsername: settings.DirectLanUsername,
        directLanPassword: settings.DirectLanPassword,
        directLanClientName: settings.DirectLanClientName,
        radioModel: settings.RadioModel,
        directLanFastSweep: settings.DirectLanFastSweep,
        directLanAudioSettings: audio,
        directLanPttActive: () =>
          ctx.CatControl.Tx?.Ptt == true || ctx.CatControl.Rx?.Ptt == true,
        directLanExternalMeterReadback: () =>
          ctx.CatControl.HasIcomMeterReadbackBackend && recentExternalMeterReadback(),
        externalCatPipeName: pipeName);
      var localAudio = new IcomDirectLanAudioDevices(
        audio, current,
        (rate, frame) => ForwardRawAudioFrame(rate, frame),
        priorAudioShutdown, ForwardNativeAf);
      current.AudioFrameReceived += OnAudioFrame;
      current.MeterReceived += OnMeter;
      devices = localAudio;
      capture = current;
      appliedOptions = audio;
      appliedConnection = identity;
      try
      {
        localAudio.Start();
        current.Start();
        return current;
      }
      catch
      {
        capture = null;
        devices = null;
        appliedOptions = null;
      appliedConnection = null;
        current.AudioFrameReceived -= OnAudioFrame;
        current.MeterReceived -= OnMeter;
        localAudio.Dispose();
        priorAudioShutdown = localAudio.EndpointShutdown;
        current.Dispose();
        throw;
      }
    }

    private void OnAudioFrame(int rate, IcomLanLpcmAudioCodec.RxFrame frame) =>
      devices?.AcceptReceiveAudio(rate, frame);

    private void ForwardRawAudioFrame(int rate, IcomLanLpcmAudioCodec.RxFrame frame)
    {
      ctx.IfAf?.AcceptNetworkIfAudio(rate, frame);
      RawAudioFrameReceived?.Invoke(rate, frame);
    }

    private void ForwardNativeAf(IcomNetworkIfBlock block)
    {
      // The operator selects the radio AF or network IF path. Never feed
      // raw IF into a digital audio decoder when IF demodulation is active.
      if (ctx.UsesNetworkIf) return;
      ctx.PublishNativeLanAf(new VE3NEA.DataEventArgs<float>
      {
        Data = block.Samples, Count = block.Samples.Length, Utc = block.Utc
      }, block.Discontinuity);
    }

    private void OnMeter(IcomMeterReading reading)
    {
      lock (meterSync)
        meters = meters.With(reading, DateTime.UtcNow);
    }

    internal void ApplyCurrentSettings(bool restartWindowsEndpoints)
    {
      IcomDirectLanSettings? original = appliedOptions;
      IcomLanSpectrumCapture? current = capture;
      if (original == null || current == null) return;

      // Existing workers retain the previous Settings root after Apply/OK.
      IcomDirectLanSettings updated = ctx.Settings.IcomDirectLan;
      original.Receive = updated.Receive;
      original.Transmit = updated.Transmit;
      original.Meters = updated.Meters;
      original.RetransmitAudio = updated.RetransmitAudio;

      if (!restartWindowsEndpoints)
      {
        devices?.UpdateSpeakerVolume();
        return;
      }

      IcomDirectLanAudioDevices? old = devices;
      devices = null;
      old?.Dispose();
      priorAudioShutdown = old?.EndpointShutdown ?? priorAudioShutdown;
      var replacement = new IcomDirectLanAudioDevices(
        original, current,
        (rate, frame) => ForwardRawAudioFrame(rate, frame),
        priorAudioShutdown, ForwardNativeAf);
      devices = replacement;
      replacement.Start();
    }

    internal void Stop()
    {
      IcomLanSpectrumCapture? oldCapture = capture;
      IcomDirectLanAudioDevices? oldDevices = devices;
      capture = null;
      devices = null;
      appliedOptions = null;
      appliedConnection = null;
      if (oldCapture == null) return;
      oldCapture.AudioFrameReceived -= OnAudioFrame;
      oldCapture.MeterReceived -= OnMeter;
      // The network session must log out before the next authenticated
      // session is created. The capture class additionally serializes all
      // Direct LAN login transactions for this radio.
      oldCapture.Dispose();
      oldDevices?.Dispose();
      priorAudioShutdown = oldDevices?.EndpointShutdown ?? priorAudioShutdown;
      lock (meterSync) meters = new IcomMeterSnapshot();
      ctx.IfAf?.NetworkIfDisconnected();
    }

    internal void ReconfigureIfActive()
    {
      if (!IsActive) return;
      Stop();
      if (NativeCatRequested(ctx.Settings) ||
          PreserveAudioOnScopeStop(
            ctx.Settings.IcomLanSpectrum.Source, ctx.Settings.IcomDirectLan))
        GetOrStart();
    }

    public void Dispose() => Stop();
  }
}
