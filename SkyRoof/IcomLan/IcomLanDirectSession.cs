using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using Serilog;

namespace SkyRoof
{
  internal readonly record struct IcomDirectLanTxAudioStatus(
    bool AudioConnected,
    bool TxEnabled,
    long UdpSent,
    double LastSentDbfs,
    long LastSentUtcTicks,
    string ModSource = "",
    bool WrongModSource = false,
    bool MutedLanLevel = false,
    long LastRemoteAudioTicks = 0,
    long AudioPingReplies = 0,
    bool HeartbeatReplyOverdue = false);

  internal enum IcomDirectLanTxLinkState
  {
    Disconnected,
    Reconnecting,
    Connected
  }

  internal static class IcomDirectLanTxLinkIndicator
  {
    internal static IcomDirectLanTxLinkState Evaluate(
      bool txEnabled, bool workerActive, bool negotiationComplete, bool txReady)
    {
      if (!txEnabled || !workerActive) return IcomDirectLanTxLinkState.Disconnected;
      if (txReady) return IcomDirectLanTxLinkState.Connected;
      return negotiationComplete
        ? IcomDirectLanTxLinkState.Disconnected
        : IcomDirectLanTxLinkState.Reconnecting;
    }
  }

  internal static class IcomDirectLanTxAudioDisplay
  {
    internal static string Format(
      IcomDirectLanTxAudioStatus status, bool catPtt, DateTime utcNow)
    {
      if (!status.TxEnabled) return "LAN TX disabled";
      if (!status.AudioConnected) return "LAN TX offline";
      if (status.LastSentUtcTicks > 0 &&
          utcNow.Ticks >= status.LastSentUtcTicks &&
          utcNow.Ticks - status.LastSentUtcTicks <
            TimeSpan.FromMilliseconds(1500).Ticks)
      {
        string warning = status.WrongModSource
          ? " · MOD≠LAN"
          : status.MutedLanLevel
            ? " · LAN MOD 0%"
            : "";
        return $"LAN TX {status.UdpSent} pkts · MIC {status.LastSentDbfs:F0} dBFS{warning}";
      }
      string last = $"LAN TX {status.UdpSent} pkts · MIC {status.LastSentDbfs:F0} dBFS";
      return catPtt ? last + " · PTT ON · no PCM" : last + " · idle";
    }
  }

  /// <summary>
  /// Minimal authenticated Icom LAN client used only for the native CI-V stream.
  ///
  /// It opens its own control session, authenticates with the radio, requests a
  /// CI-V media stream and enables model-selected Icom scope output on that stream.
  /// Unlike RS-BA1's virtual COM path, the LAN CI-V stream exposes the radio's
  /// combined one-division waveform, so a complete 475-bin sweep can be delivered
  /// in one CI-V frame.
  ///
  /// Packet layout and authentication follow the RS-BA1-compatible transport
  /// fields observed by wfview, SDR9700 and AetherSDR. Direct LAN is an
  /// experimental, independently authenticated session; it is never required
  /// for the normal SkyCAT or passive RS-BA1 paths.
  /// </summary>
  internal sealed class IcomLanDirectSession : IDisposable
  {
    private const int DefaultControlPort = 50001;
    private const int DefaultCivPort = 50002;
    private const int DefaultAudioPort = 50003;

    private const int LoginSize = 0x80;
    private const int LoginResponseSize = 0x60;
    private const int AuthSize = 0x40;
    private const int ConnInfoSize = 0x90;
    private const int StatusSize = 0x50;
    private const int CapabilitiesHeaderSize = 0x42;
    private const int RadioCapabilitySize = 0x66;
    private const ushort MacIdentityCapability = 0x8010;
    private const byte Lpcm16MonoCodec = 0x04;

    private readonly IPAddress RadioAddress;
    private readonly int ControlPort;
    private readonly string Username;
    private readonly string Password;
    private readonly string ClientName;
    internal IcomDirectLanSettings AudioOptions { get; init; } = new();

    private readonly Channel<float[]> TxAudio = Channel.CreateBounded<float[]>(
      new BoundedChannelOptions(12)
      {
        SingleReader = true,
        SingleWriter = true,
        FullMode = BoundedChannelFullMode.DropOldest
      });
    // The transport loop owns the CI-V socket. UI events only enqueue validated
    // writes; a bounded single-reader queue preserves command order and never
    // blocks waveform/audio receive or a high-priority SkyCAT PTT transaction.
    private readonly Channel<byte[]> ScopeControlWrites =
      Channel.CreateBounded<byte[]>(new BoundedChannelOptions(48)
      {
        SingleReader = true,
        SingleWriter = false,
        FullMode = BoundedChannelFullMode.Wait
      });
    private long ScopeControlWritesSent;

    internal string? ExternalCatPipeName { get; init; }
    internal bool ScopeControlReady => ExternalCatPipeName == null && IsStreaming && !Disposed;

    internal bool TryQueueScopeControl(IcomScopeControlRequest request)
    {
      if (!ScopeControlReady) return false;
      try
      {
        byte[] frame = IcomDirectScopeControlCodec.Encode(RadioCivAddress, request);
        return ScopeControlWrites.Writer.TryWrite(frame);
      }
      catch (ArgumentException ex)
      {
        Log.Warning(ex, "Invalid Direct LAN scope control {Kind}", request.Kind);
        return false;
      }
    }

    private readonly SemaphoreSlim AudioSendLock = new(1, 1);
    private readonly object AudioHistoryLock = new();
    private readonly Dictionary<ushort, byte[]> AudioTxHistory = new();
    private readonly Queue<ushort> AudioTxOrder = new();
    private ushort AudioOuterSeq = 1;
    private ushort AudioPayloadSeq;
    private uint NegotiatedRxRate;
    private uint NegotiatedTxRate;
    private volatile bool AudioTxReady;
    private volatile bool AudioLinkConnected;
    private volatile bool AudioTxNegotiationComplete;
    private readonly IcomLanAudioHeartbeat AudioHeartbeat = new();
    private long AudioConnectedTicks;
    // A radio may not echo every client-initiated audio ping. Missing a
    // matching reply is diagnostic evidence only, not a revoked TX grant.
    internal bool IsTxUdpReady =>
      AudioLinkConnected && AudioTxReady && IsStreaming && !Disposed;
    internal bool HasCompletedTxNegotiation => AudioTxNegotiationComplete;
    private long AudioTxRejectedWithoutPtt;
    private long AudioRxDatagrams;
    private long AudioRxDecodedFrames;
    private long AudioRxRejectedFrames;
    private long MeterReadRequests;
    private long MeterReadbacks;
    private long AudioTxDatagrams;
    private long AudioTxFrames;
    private long AudioTxLateTicks;
    private long AudioTxCaptureOverflows;
    private long AudioTxPttInterruptions;
    private long AudioTxPaddedSamples;
    private long AudioTxOverflowSamples;
    private int AudioTxBufferedSamples;
    private double LastSentAudioDbfs = -120;
    private double LastAgcGainDb;
    private long AgcProcessedFrames;
    private long LastSentAudioTicks;
    private readonly IcomLanModInputState ModInputState;
    private bool UsesWlanModRegisters => ExpectedScopeProfile.Model == "IC-705";
    private bool HasKnownModRegisters => UsesWlanModRegisters || ExpectedScopeProfile.Model == "IC-9700";
    private DateTime LastModInputPollUtc;
    private int NextModInputPollIndex;
    internal Func<bool>? ExternalMeterReadbackAvailable { get; init; }
    internal IcomDirectLanTxAudioStatus TxAudioStatus => new(
      AudioLinkConnected, AudioOptions.Transmit.Enabled,
      Interlocked.Read(ref AudioTxDatagrams),
      Volatile.Read(ref LastSentAudioDbfs),
      Interlocked.Read(ref LastSentAudioTicks),
      ModInputState.Description,
      ModInputState.ConfirmedWrongSource,
      ModInputState.ConfirmedZeroLanLevel,
      AudioHeartbeat.LastRemoteTicks,
      AudioHeartbeat.MatchedReplies,
      AudioLinkConnected && AudioTxReady &&
        AudioHeartbeat.HasUnconfirmedReplyGap(
          DateTime.UtcNow.Ticks, Interlocked.Read(ref AudioConnectedTicks),
          Interlocked.Read(ref AudioTxDatagrams), TimeSpan.FromSeconds(12)));
    private DateTime LastAudioDiagnosticsUtc;
    internal Func<bool>? IsPttActive { get; init; }

    private IcomMeterKind? PendingMeter;
    private DateTime PendingMeterUtc;
    private DateTime LastMeterPollUtc;
    private int NextMeterIndex;
    internal event Action<IcomMeterReading>? MeterReceived;

    private UdpClient? Control;
    private UdpClient? Civ;
    private UdpClient? AudioSink;

    private readonly SemaphoreSlim ControlSendLock = new(1, 1);
    private readonly SemaphoreSlim CivSendLock = new(1, 1);

    private readonly Dictionary<ushort, byte[]> ControlTxHistory = new();
    private readonly Queue<ushort> ControlTxOrder = new();
    private readonly Dictionary<ushort, byte[]> CivTxHistory = new();
    private readonly Queue<ushort> CivTxOrder = new();

    private ushort ControlOuterSeq = 1;
    private ushort CivOuterSeq = 1;
    private ushort CivInnerSeq;
    private ushort AuthInnerSeq;

    private uint ControlLocalSid;
    private uint ControlRemoteSid;
    private uint CivLocalSid;
    private uint CivRemoteSid;
    private uint AudioLocalSid;
    private uint AudioRemoteSid;

    private byte[] AuthId = new byte[6];
    private byte[] RadioGuid = new byte[16];
    private readonly byte[] RadioMacAddress = new byte[6];
    private ushort RadioCommonCapability;
    private ushort RadioRxSampleCapabilities;
    private ushort RadioTxSampleCapabilities;
    private uint RadioBaudRate;
    private string RadioAudioName = string.Empty;
    private byte RadioCivAddress;
    private string RadioName = string.Empty;
    private readonly IcomRadioProfile ExpectedScopeProfile;
    private readonly IcomScopeFilterSurvey filterSurvey;
    internal IcomScopeHardwareFilter? HardwareFilter => filterSurvey.Latest;
    internal void RefreshHardwareFilter() => filterSurvey.RequestRefresh();
    internal bool PreferFastScopeSweep { get; init; }
    private readonly IcomNativeCivSequenceTracker CivRxSequences = new();
    private long LastNativeScopeTicks;
    private DateTime NativeStreamStartedUtc;
    private int RemoteCivPort = DefaultCivPort;
    private int RemoteAudioPort = DefaultAudioPort;

    private ushort? PendingRenewalInnerSequence;
    private byte[] PendingRenewalAuthId = Array.Empty<byte>();
    private DateTime LastAuthRequestUtc = DateTime.MinValue;

    private DateTime LastControlIdleUtc = DateTime.MinValue;
    private DateTime LastControlPingUtc = DateTime.MinValue;
    private DateTime LastCivIdleUtc = DateTime.MinValue;
    private DateTime LastCivPingUtc = DateTime.MinValue;
    private DateTime LastAuthUtc = DateTime.MinValue;
    private DateTime LastScopeCommandUtc = DateTime.MinValue;

    private ushort ControlPingSeq = 2;
    private ushort CivPingSeq = 1;
    private ushort AudioPingSeq = 1;
    private ushort AudioPingInnerSeq = 0x8304;
    private ushort PingInnerSeq = 0x8304;

    private bool Disposed;

    internal event Action<byte[]>? CivDataReceived;
    internal event Action<string>? StatusChanged;
    internal event Action<int, IcomLanLpcmAudioCodec.RxFrame>? AudioFrameReceived;

    internal bool IsAuthenticated { get; private set; }
    internal bool IsStreaming { get; private set; }
    internal int LocalCivPort { get; private set; }
    internal int RemoteCivPortNumber => RemoteCivPort;
    internal long DatagramCount { get; private set; }
    internal long CivPayloadCount { get; private set; }
    internal long NativeCivDuplicates => CivRxSequences.Duplicates;
    internal long NativeCivSequenceGaps => CivRxSequences.MissingPackets;
    internal long NativeCivReordered => CivRxSequences.Reordered;

    internal void MarkNativeScopeWaveformReceived() =>
      Interlocked.Exchange(ref LastNativeScopeTicks, DateTime.UtcNow.Ticks);

    internal IcomLanDirectSession(
      string radioAddress,
      int controlPort,
      string username,
      string password,
      string clientName,
      IcomRadioProfile? expectedScopeProfile = null)
    {
      if (!IPAddress.TryParse(radioAddress, out IPAddress? address) ||
          address.AddressFamily != AddressFamily.InterNetwork)
        throw new ArgumentException(
          "Direct Icom LAN requires an explicit IPv4 radio address.",
          nameof(radioAddress));

      if (string.IsNullOrWhiteSpace(username))
        throw new ArgumentException(
          "Direct Icom LAN requires the radio network username.",
          nameof(username));

      if (string.IsNullOrEmpty(password))
        throw new ArgumentException(
          "Direct Icom LAN requires the radio network password.",
          nameof(password));

      RadioAddress = address;
      ExpectedScopeProfile = expectedScopeProfile ?? IcomRadioProfiles.Ic9700;
      filterSurvey = new(ExpectedScopeProfile);
      ModInputState = new(UsesWlanModRegisters);
      ControlPort = Math.Clamp(controlPort, 1, 65535);
      Username = username.Trim();
      Password = password;
      ClientName = NormalizeClientName(clientName);
    }

    private IcomNativeWaveform? digitalWaveform;

    internal IcomNativeWaveform ReserveDigitalWaveform(byte[] pcm) =>
      ReserveDigitalAudio(rate => new IcomNativeWaveform(pcm, rate));

    internal IcomNativeWaveform ReserveDigitalTone(Func<(double Hz, float Gain)> tone) =>
      ReserveDigitalAudio(rate => new IcomNativeWaveform(tone, rate));

    private IcomNativeWaveform ReserveDigitalAudio(Func<int, IcomNativeWaveform> create)
    {
      if (!IsTxUdpReady || !AudioOptions.Transmit.Enabled)
        throw new IOException("Icom network TX audio is not negotiated.");
      if (IsPttActive?.Invoke() == true)
        throw new IOException("Radio is already transmitting; cannot reserve digital audio.");
      var waveform = create(checked((int)NegotiatedTxRate));
      while (true)
      {
        var previous = Volatile.Read(ref digitalWaveform);
        if (!IsTxUdpReady || !AudioOptions.Transmit.Enabled || IsPttActive?.Invoke() == true ||
            (previous != null && (!previous.IsDisposed || IsPttActive?.Invoke() == true)))
        {
          waveform.Dispose();
          throw new IOException("Native TX session disconnected or already has a digital audio owner.");
        }
        if (Interlocked.CompareExchange(ref digitalWaveform, waveform, previous) == previous)
        {
          if (!IsTxUdpReady) waveform.Fail(new IOException("Native TX session disconnected."));
          return waveform;
        }
      }
    }

    internal bool TryQueueTransmitAudio(float[] samples, int count)
    {
      // This transport never asserts PTT. An active CAT PTT readback is
      // required at both capture and UDP-send time; stale audio is discarded.
      if (Volatile.Read(ref digitalWaveform) != null || !AudioOptions.Transmit.Enabled || !AudioTxReady ||
          count <= 0 || count > samples.Length)
        return false;
      if (IsPttActive?.Invoke() != true)
      {
        Interlocked.Increment(ref AudioTxRejectedWithoutPtt);
        return false;
      }

      var copy = new float[count];
      Array.Copy(samples, copy, count);
      // DropOldest retains the latest voice if WASAPI catches up in a burst.
      // Track how often a full 12-callback queue may have evicted old PCM.
      if (TxAudio.Reader.Count >= 12)
        Interlocked.Increment(ref AudioTxCaptureOverflows);
      return TxAudio.Writer.TryWrite(copy);
    }

    internal async Task RunAsync(CancellationToken token)
    {
      ThrowIfDisposed();

      IPAddress localAddress = ResolveLocalAddress(RadioAddress, ControlPort);

      using UdpClient control = CreateBoundClient(localAddress);
      Control = control;
      control.Connect(RadioAddress, ControlPort);

      int controlLocalPort =
        ((IPEndPoint)control.Client.LocalEndPoint!).Port;
      ControlLocalSid = BuildSessionId(localAddress, controlLocalPort);

      using UdpClient civ = CreateBoundClient(localAddress);
      civ.Client.ReceiveBufferSize = 1_048_576;
      Civ = civ;
      LocalCivPort = ((IPEndPoint)civ.Client.LocalEndPoint!).Port;
      CivLocalSid = BuildSessionId(localAddress, LocalCivPort);

      using UdpClient audio = CreateBoundClient(localAddress);
      AudioSink = audio;
      int localAudioPort =
        ((IPEndPoint)audio.Client.LocalEndPoint!).Port;
      AudioLocalSid = BuildSessionId(localAddress, localAudioPort);

      try
      {
      Publish(
        $"Direct Icom LAN (experimental): authenticating {RadioAddress}:{ControlPort} " +
        $"as '{Username}'...");

      await StartCommonHandshakeAsync(
        control,
        isControl: true,
        token);

      (ushort loginSequence, ushort loginRequestId) =
        await SendLoginAsync(control, token);

      byte[] loginReply = await ReceiveMatchingAsync(
        control,
        packet => IsMatchingLoginReply(
          packet,
          ControlLocalSid,
          ControlRemoteSid,
          loginSequence,
          loginRequestId),
        TimeSpan.FromSeconds(3),
        token, "control login");

      if (loginReply.AsSpan(0x30, 4).SequenceEqual(
            new byte[] { 0xFF, 0xFF, 0xFF, 0xFE }))
        throw new InvalidOperationException(
          "Icom radio rejected the network username/password.");

      AuthId = loginReply.AsSpan(0x1A, 6).ToArray();
      IsAuthenticated = true;
      Publish("Direct Icom LAN: login correlated; requesting radio capabilities and authentication token...");

      byte[] capabilitiesAuthId = AuthId.ToArray();
      ushort capabilitiesSequence =
        await SendAuthAsync(control, 0x02, token);

      byte[] initialAuthId = AuthId.ToArray();
      ushort initialAuthSequence =
        await SendAuthAsync(control, 0x05, token);
      LastAuthRequestUtc = DateTime.UtcNow;

      bool gotCapabilities = false;
      bool gotAuthOk = false;
      DateTime authDeadline = DateTime.UtcNow.AddSeconds(5);

      while ((!gotCapabilities || !gotAuthOk) &&
             DateTime.UtcNow < authDeadline)
      {
        byte[] packet = await ReceiveOneAsync(
          control,
          TimeSpan.FromMilliseconds(750),
          token);

        if (packet.Length == 0)
          continue;

        await HandleCommonPacketAsync(
          control,
          isControl: true,
          packet,
          token);

        if (!gotCapabilities &&
            IsMatchingCapabilitiesResponse(
              packet,
              ControlLocalSid,
              ControlRemoteSid,
              capabilitiesSequence,
              capabilitiesAuthId))
        {
          ParseCapabilities(packet);
          gotCapabilities = true;
          Publish(
            $"Direct Icom LAN: found {RadioName}, CI-V 0x{RadioCivAddress:X2}, " +
            $"RX caps 0x{RadioRxSampleCapabilities:X4}, TX caps 0x{RadioTxSampleCapabilities:X4}, " +
            $"baud {RadioBaudRate:N0}.");
        }
        else if (!gotAuthOk &&
                 IsMatchingAuthReply(
                   packet,
                   ControlLocalSid,
                   ControlRemoteSid,
                   0x05,
                   initialAuthSequence,
                   initialAuthId))
        {
          uint response = BinaryPrimitives.ReadUInt32LittleEndian(
            packet.AsSpan(0x30, 4));

          AuthId = packet.AsSpan(0x1A, 6).ToArray();
          gotAuthOk = true;
          LastAuthUtc = DateTime.UtcNow;
          PendingRenewalInnerSequence = null;

          if (response != 0)
          {
            Publish(
              $"Direct Icom LAN: radio reissued authentication state " +
              $"(0x{response:X8}); stream ownership still requires a correlated grant.");
          }
        }
      }

      if (!gotCapabilities)
        throw new TimeoutException(
          "Icom radio did not return a correlated LAN capabilities response.");

      if (!gotAuthOk)
        throw new TimeoutException(
          "Icom radio did not return a correlated authentication-token response.");

      // The authenticated radio capabilities reply identifies the hardware.
      // Match the configured decoder before opening any waveform control
      // stream: IC-905 10 GHz metadata differs from IC-9700/IC-705.
      if (!IcomRadioProfiles.SupportsAuthenticatedScope(
            RadioName, ExpectedScopeProfile))
        throw new NotSupportedException(
          $"Direct Icom LAN scope model mismatch: radio reports '{RadioName}' " +
          $"(CI-V 0x{RadioCivAddress:X2}), configured Scope model is " +
          $"'{ExpectedScopeProfile.Model}'. Select the matching model.");

      if (ExternalCatPipeName != null && (ExpectedScopeProfile.Model != "IC-705" || RadioCivAddress != 0xA4))
        throw new NotSupportedException("Native SkyCAT requires the IC-705 rig profile and CI-V address A4.");

      NegotiatedRxRate = AudioOptions.Receive.Enabled
        ? ChooseSampleRate(AudioOptions.Receive.SampleRate, RadioRxSampleCapabilities)
        : 0;
      // The microphone capture clock is configured to the operator's
      // requested rate. Do not silently negotiate another TX rate and
      // distort audio; leave TX audio inactive if the radio lacks that rate.
      uint selectedTx = (uint)AudioOptions.Transmit.SampleRate;
      NegotiatedTxRate = AudioOptions.Transmit.Enabled &&
        ChooseSampleRate(AudioOptions.Transmit.SampleRate,
          RadioTxSampleCapabilities) == selectedTx
          ? selectedTx : 0;

      if (AudioOptions.Receive.Enabled && NegotiatedRxRate == 0)
        Publish("Direct LAN: radio does not advertise supported RX audio sample rates.");
      if (AudioOptions.Transmit.Enabled && NegotiatedTxRate == 0)
        Publish("Direct LAN: radio does not advertise supported TX audio sample rates.");
      Log.Information(
        "Direct LAN media negotiated: RX={RxRate}Hz codec={RxCodec}; TX={TxRate}Hz codec={TxCodec}; CI-V 0x{CivAddress:X2}; scope remains independent",
        NegotiatedRxRate, AudioOptions.Receive.Codec,
        NegotiatedTxRate, AudioOptions.Transmit.Codec, RadioCivAddress);
      byte[] streamAuthId = AuthId.ToArray();
      ushort streamSequence = await SendStreamRequestAsync(
        control,
        LocalCivPort,
        localAudioPort,
        token);

      Publish(
        $"Direct Icom LAN: requesting correlated native CI-V stream on local UDP/{LocalCivPort}...");

      bool streamAccepted = false;
      DateTime streamDeadline = DateTime.UtcNow.AddSeconds(6);

      while (!streamAccepted && DateTime.UtcNow < streamDeadline)
      {
        byte[] packet = await ReceiveOneAsync(
          control,
          TimeSpan.FromMilliseconds(750),
          token);

        if (packet.Length == 0)
          continue;

        await HandleCommonPacketAsync(
          control,
          isControl: true,
          packet,
          token);

        if (IsMatchingStreamStatus(
              packet,
              ControlLocalSid,
              ControlRemoteSid,
              streamSequence,
              streamAuthId))
        {
          uint error = BinaryPrimitives.ReadUInt32LittleEndian(
            packet.AsSpan(0x30, 4));
          bool disconnected = packet[0x40] == 0x01;

          if (error != 0 || disconnected)
            throw new InvalidOperationException(
              $"Icom radio rejected the direct LAN media-stream request " +
              $"(error 0x{error:X8}, disconnected={disconnected}). " +
              "Close RS-BA1/other remote clients before starting experimental Direct LAN.");

          int civPort = BinaryPrimitives.ReadUInt16BigEndian(
            packet.AsSpan(0x42, 2));
          int audioPort = BinaryPrimitives.ReadUInt16BigEndian(
            packet.AsSpan(0x46, 2));

          if (civPort > 0)
          {
            RemoteCivPort = civPort;
            streamAccepted = true;
          }

          if (audioPort > 0)
            RemoteAudioPort = audioPort;
        }
        else if (IsMatchingStreamGrant(
                   packet,
                   ControlLocalSid,
                   ControlRemoteSid,
                   streamSequence,
                   streamAuthId))
        {
          streamAccepted = packet[0x60] == 0x01;
        }
      }

      if (!streamAccepted)
        throw new TimeoutException(
          "Icom radio did not return a correlated grant for the requested direct CI-V stream. " +
          "Close RS-BA1/other remote clients before retrying experimental Direct LAN.");

      control.Client.ReceiveTimeout = 1000;

      civ.Connect(RadioAddress, RemoteCivPort);
      await StartCommonHandshakeAsync(
        civ,
        isControl: false,
        token);

      await SendOpenCloseAsync(civ, close: false, token);
      await Task.Delay(80, token);

      IsStreaming = true;
      NativeStreamStartedUtc = DateTime.UtcNow;
      Publish(
        $"Direct Icom LAN native CI-V connected: " +
        $"{RadioAddress}:{RemoteCivPort} -> local UDP/{LocalCivPort}.");

      using var audioLifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
      Task audioDrain = Task.CompletedTask;
      Task audioTransmit = Task.CompletedTask;
      Task audioKeepAlive = Task.CompletedTask;
      if ((NegotiatedRxRate != 0 || NegotiatedTxRate != 0) && RemoteAudioPort > 0)
      {
        try
        {
          audio.Connect(RadioAddress, RemoteAudioPort);
          AudioRemoteSid = await StartAudioHandshakeAsync(audio, token);
          Interlocked.Exchange(ref AudioConnectedTicks, DateTime.UtcNow.Ticks);
          AudioLinkConnected = true;
          audioDrain = DrainAudioAsync(
            audio, (int)NegotiatedRxRate, audioLifetime.Token);
          audioKeepAlive = KeepAudioAliveAsync(audio, audioLifetime.Token);
          AudioTxReady = NegotiatedTxRate != 0;
          Publish(
            $"Direct LAN audio UDP/{RemoteAudioPort} ready: RX={NegotiatedRxRate}Hz, TX={NegotiatedTxRate}Hz. " +
            "Check the radio's LAN AF/MOD input/output selections.");
          Log.Information(
            "Direct LAN audio session established on UDP/{Port}: RX {RxRate} Hz, TX {TxRate} Hz",
            RemoteAudioPort, NegotiatedRxRate, NegotiatedTxRate);
          if (AudioTxReady)
            audioTransmit = TransmitAudioAsync(audio, audioLifetime.Token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
          audioLifetime.Cancel();
          throw;
        }
        catch (Exception ex)
        {
          audioLifetime.Cancel();
          // A successful CI-V handshake is not a usable audio session.
          // Renew the *whole* authenticated media grant: merely keeping
          // scope/CI-V alive leaves LAN audio permanently disconnected.
          AudioTxReady = false;
          AudioLinkConnected = false;
          Log.Warning(ex,
            "Direct LAN audio handshake failed; renewing authenticated media session");
          Publish("Direct LAN AUDIO FAILED: " + ex.GetType().Name +
            "; reauthenticating CI-V and audio together.");
          throw new IOException("Direct LAN audio handshake failed; reconnect required.", ex);
        }
      }
      AudioTxNegotiationComplete = true;

      try
      {
        if (ExternalCatPipeName == null)
          await SendScopeConfigurationAsync(civ, token);
        if (ExternalCatPipeName == null && PreferFastScopeSweep)
        {
          foreach (byte[] frame in BuildFastSweepCommands(
                     RadioCivAddress, ExpectedScopeProfile.ReceiverCount))
            await SendCivDataAsync(civ, frame, token);
          Publish("Direct Icom LAN: FAST scope sweep requested (radio-side setting).");
        }
        await RunStreamingLoopsAsync(
          control,
          civ,
          audioDrain,
          audioKeepAlive,
          audioTransmit,
          token);
      }
      finally
      {
        IsStreaming = false;
        AudioTxReady = false;
        AudioLinkConnected = false;
        audioLifetime.Cancel();
        TxAudio.Writer.TryComplete();

        try
        {
          await SendOpenCloseAsync(civ, close: true, CancellationToken.None);
        }
        catch (Exception ex)
        {
          Log.Debug("Icom Direct LAN close handshake failed ({Type})", ex.GetType().Name);
        }

        try
        {
          await Task.WhenAll(audioDrain, audioTransmit, audioKeepAlive)
            .WaitAsync(TimeSpan.FromMilliseconds(400));
        }
        catch (OperationCanceledException) when (audioLifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
          Log.Debug("Icom Direct LAN audio workers did not settle ({Type})",
            ex.GetType().Name);
        }
      }
      }
      finally
      {
        await CloseAuthenticatedSessionAsync(control, civ, audio);
      }
    }

    private async Task CloseAuthenticatedSessionAsync(
      UdpClient control, UdpClient civ, UdpClient audio)
    {
      Volatile.Read(ref digitalWaveform)?.Fail(new IOException("Native Icom TX session disconnected."));
      AudioTxReady = false;
      AudioLinkConnected = false;
      AudioTxNegotiationComplete = false;
      IsStreaming = false;
      // Release the token before sending packet 0x05. This gives the
      // radio a chance to answer the correlated logout request while
      // its control session still exists; disconnect packets follow
      // even when no logout reply arrives.
      if (IsAuthenticated)
      {
        byte[] logoutAuthId = AuthId.ToArray();
        try
        {
          ushort sequence = await SendAuthAsync(
            control, 0x01, CancellationToken.None);
          try
          {
            byte[] reply = await ReceiveMatchingAsync(
              control,
              packet => IsMatchingAuthReply(
                packet, ControlLocalSid, ControlRemoteSid,
                0x01, sequence, logoutAuthId),
              TimeSpan.FromMilliseconds(400), CancellationToken.None,
              "logout");
            uint result = BinaryPrimitives.ReadUInt32LittleEndian(
              reply.AsSpan(0x30, 4));
            if (result == 0)
              Log.Information("Direct Icom LAN token logout acknowledged by radio");
            else
              Log.Warning("Direct Icom LAN token logout returned {Code:X8}", result);
          }
          catch (TimeoutException)
          {
            Log.Warning(
              "Direct Icom LAN token logout unconfirmed (400ms); sending control disconnect");
          }
        }
        catch (Exception ex)
        {
          Log.Warning(ex, "Direct Icom LAN token logout could not be sent");
        }
        IsAuthenticated = false;
      }

      // An incomplete grant may have established only one or two
      // media streams. Release each stream whose handshake succeeded.
      if (AudioRemoteSid != 0)
        await TryDisconnectStreamAsync(
          audio, AudioLocalSid, AudioRemoteSid, audioStream: true);
      if (CivRemoteSid != 0)
        await TryDisconnectStreamAsync(
          civ, CivLocalSid, CivRemoteSid, audioStream: false);
      if (ControlRemoteSid != 0)
        await TryDisconnectStreamAsync(
          control, ControlLocalSid, ControlRemoteSid, audioStream: false);
    }

    internal static byte[] BuildDisconnectPacket(
      uint localSid, uint remoteSid) =>
      BuildControlPacket(0x0005, 0, localSid, remoteSid);

    private async Task TryDisconnectStreamAsync(
      UdpClient socket, uint localSid, uint remoteSid, bool audioStream)
    {
      try
      {
        byte[] packet = BuildDisconnectPacket(localSid, remoteSid);
        // This is an idempotent datagram, not a tracked auth mutation.
        // Sending twice follows RS-BA1 stream teardown convention.
        for (int n = 0; n < 2; n++)
        {
          if (audioStream)
            await SendAudioRawAsync(socket, packet, CancellationToken.None);
          else
            await socket.SendAsync(packet, CancellationToken.None);
        }
        Log.Information(
          "Direct LAN {Stream} UDP disconnect sent (local=0x{Local:X8}, remote=0x{Remote:X8})",
          audioStream ? "audio" : ReferenceEquals(socket, Control) ? "control" : "CI-V",
          localSid, remoteSid);
      }
      catch (Exception ex)
      {
        Log.Warning(ex, "Direct LAN UDP disconnect failed for local SID 0x{Sid:X8}",
          localSid);
      }
    }

    // The audio UDP socket has independent workers. If its RX or keepalive
    // worker exits unexpectedly while native CI-V remains healthy, leaving
    // the LAN session alive produces permanently silent receive audio.
    // Promote that failure into the existing authenticated media recovery.
    internal static Task<Task>? MonitorAudioWorkers(
      bool connected, bool transmitReady,
      Task audioDrain, Task audioKeepAlive, Task audioTransmit)
    {
      if (!connected) return null;
      return transmitReady
        ? Task.WhenAny(audioDrain, audioKeepAlive, audioTransmit)
        : Task.WhenAny(audioDrain, audioKeepAlive);
    }

    private async Task RunStreamingLoopsAsync(
      UdpClient control,
      UdpClient civ,
      Task audioDrain,
      Task audioKeepAlive,
      Task audioTransmit,
      CancellationToken token)
    {
      Task<Task>? audioWorkerExit = MonitorAudioWorkers(
        AudioLinkConnected, AudioTxReady, audioDrain, audioKeepAlive, audioTransmit);
      // Cancel and observe both UDP receive tasks before attempting to
      // consume a correlated logout reply on the same control socket.
      using var readerLifetime =
        CancellationTokenSource.CreateLinkedTokenSource(token);
      using var bridge = ExternalCatPipeName == null ? null : new IcomWlanCatBridge(ExternalCatPipeName);
      if (bridge != null) CivDataReceived += bridge.Offer;
      var catCommands = Channel.CreateBounded<byte[]>(1);
      Task? catExit = bridge?.RunAsync((frame, ct) => catCommands.Writer.WriteAsync(frame, ct).AsTask(), readerLifetime.Token);
      Task<byte[]>? catCommand = bridge == null ? null : catCommands.Reader.ReadAsync(readerLifetime.Token).AsTask();
      Task<UdpReceiveResult> controlReceive =
        control.ReceiveAsync(readerLifetime.Token).AsTask();
      Task<UdpReceiveResult> civReceive =
        civ.ReceiveAsync(readerLifetime.Token).AsTask();
      using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
      Task<bool> tick = timer.WaitForNextTickAsync(token).AsTask();

      try
      {
      while (!token.IsCancellationRequested)
      {
        Task completed = await WaitForStreamWorkAsync(controlReceive, civReceive, tick,
          audioWorkerExit, catExit, catCommand);
        if (catCommand != null && completed == catCommand)
        {
          await SendCivDataAsync(civ, await catCommand, token);
          catCommand = catCommands.Reader.ReadAsync(readerLifetime.Token).AsTask();
        }
        else if (completed == controlReceive)
          controlReceive = await ReceiveStreamingPacketAsync(control, controlReceive, HandleControlPacketAsync, readerLifetime.Token, token);
        else if (completed == civReceive)
          civReceive = await ReceiveStreamingPacketAsync(civ, civReceive, HandleCivPacketAsync, readerLifetime.Token, token);
        else
        {
          if (!await tick)
            break;

          await MaintenanceTickAsync(
            control,
            civ,
            token);

          tick = timer.WaitForNextTickAsync(token).AsTask();
        }
      }
      }
      finally
      {
        readerLifetime.Cancel();
        if (bridge != null) CivDataReceived -= bridge.Offer;
        try
        {
          await Task.WhenAll(controlReceive, civReceive, catExit ?? Task.CompletedTask, catCommand ?? (Task)Task.CompletedTask)
            .WaitAsync(TimeSpan.FromMilliseconds(500));
        }
        catch (OperationCanceledException) when (readerLifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
          Log.Debug(ex, "Direct LAN receive readers stopped during media teardown");
        }
      }
    }

    private async Task<Task<UdpReceiveResult>> ReceiveStreamingPacketAsync(UdpClient socket,
      Task<UdpReceiveResult> pending, Func<UdpClient, byte[], CancellationToken, Task> handle,
      CancellationToken receiveToken, CancellationToken token)
    {
      UdpReceiveResult result = await pending;
      DatagramCount++;
      await handle(socket, result.Buffer, token);
      return socket.ReceiveAsync(receiveToken).AsTask();
    }

    private static async Task<Task> WaitForStreamWorkAsync(Task control, Task civ, Task tick,
      Task<Task>? audioExit, Task? catExit, Task? catCommand)
    {
      var active = new List<Task> { control, civ, tick };
      if (audioExit != null) active.Add(audioExit);
      if (catExit != null) active.Add(catExit);
      if (catCommand != null) active.Add(catCommand);
      Task completed = await Task.WhenAny(active);
      if (catExit != null && completed == catExit)
      {
        await catExit;
        throw new IOException("SkyCAT CI-V pipe disconnected; renew the authenticated WLAN grant.");
      }
      if (audioExit != null && completed == audioExit)
      {
        await await audioExit;
        throw new IOException("Direct LAN audio UDP worker stopped; renewing media session.");
      }
      return completed;
    }

    private async Task MaintenanceTickAsync(
      UdpClient control,
      UdpClient civ,
      CancellationToken token)
    {
      DateTime now = DateTime.UtcNow;

      await MaintainControlSessionAsync(control, civ, now, token);
      // SkyCAT exclusively owns command/ACK transactions when attached.
      // Direct scope/meter/MOD polling cannot compete for a generic FB ACK.
      if (ExternalCatPipeName != null) { ReportAudioDiagnostics(now); return; }

      // At most one operator scope write per 50-ms tick; keep the native
      // session responsive to auth, pings, audio and incoming 475-bin sweeps.
      if (ScopeControlWrites.Reader.TryRead(out byte[]? scopeWrite))
      {
        await SendCivDataAsync(civ, scopeWrite, token);
        Interlocked.Increment(ref ScopeControlWritesSent);
      }

      await PollMetersAsync(civ, now, token);
      await PollModInputAsync(civ, now, token);
      if (IsPttActive?.Invoke() != true && filterSurvey.Next(RadioCivAddress, now) is byte[] filterQuery)
        await SendCivDataAsync(civ, filterQuery, token);
      ReportAudioDiagnostics(now);

      // Do not invalidate an authenticated audio stream merely because
      // the IC-9700 has not echoed our optional audio UDP pings. v1.80
      // treated an unconfirmed heartbeat as a revoked media grant and
      // forced reauthentication after PTT OFF, causing a yellow TX light
      // on the next PTT. Actual radio Disconnect (0x0005), socket/worker
      // errors, and authenticated control failures still trigger recovery.

      DateTime lastSweepUtc = new DateTime(
        Math.Max(0, Interlocked.Read(ref LastNativeScopeTicks)),
        DateTimeKind.Utc);
      if (IcomScopeRecoveryPolicy.ShouldReassert(
            now, LastScopeCommandUtc, lastSweepUtc))
        await SendScopeConfigurationAsync(civ, token);

      // A missed waveform is first repaired in-place by 27 10 / 27 11.
      // If the native stream has had no complete sweep for 25 seconds,
      // the session's media ownership is likely stale even if UDP idle
      // and authentication pings still arrive: restart the login/CI-V/audio
      // transaction rather than leaving a permanently frozen waterfall.
      if (ShouldRestartStalledScope(now, NativeStreamStartedUtc, lastSweepUtc))
        throw new TimeoutException(
          "Direct LAN 475-bin scope stalled for 25 seconds despite CI-V reassert; renewing media session.");
    }

    private async Task MaintainControlSessionAsync(
      UdpClient control,
      UdpClient civ,
      DateTime now,
      CancellationToken token)
    {
      if ((now - LastControlIdleUtc).TotalMilliseconds >= 1000)
      {
        await SendIdleAsync(
          control,
          isControl: true,
          token);
        LastControlIdleUtc = now;
      }

      if ((now - LastCivIdleUtc).TotalMilliseconds >= 1000)
      {
        await SendIdleAsync(
          civ,
          isControl: false,
          token);
        LastCivIdleUtc = now;
      }

      if ((now - LastControlPingUtc).TotalSeconds >= 3)
      {
        await SendPingAsync(
          control,
          isControl: true,
          ControlPingSeq++,
          replyId: null,
          token);
        LastControlPingUtc = now;
      }

      if ((now - LastCivPingUtc).TotalSeconds >= 3)
      {
        await SendPingAsync(
          civ,
          isControl: false,
          CivPingSeq++,
          replyId: null,
          token);
        LastCivPingUtc = now;
      }

      // The radio silently expires media ownership if authentication renewal is
      // not acknowledged. Track the request, not merely the send time: an
      // unrelated/stale token reply must not extend this session's lifetime.
      if (PendingRenewalInnerSequence.HasValue)
      {
        if ((now - LastAuthUtc).TotalSeconds >= 50)
          throw new TimeoutException(
            "Direct Icom LAN authentication renewal was not acknowledged.");

        if ((now - LastAuthRequestUtc).TotalMilliseconds >= 2500)
        {
          PendingRenewalAuthId = AuthId.ToArray();
          PendingRenewalInnerSequence =
            await SendAuthAsync(control, 0x05, token);
          LastAuthRequestUtc = now;
        }
      }
      else if ((now - LastAuthUtc).TotalSeconds >= 20)
      {
        PendingRenewalAuthId = AuthId.ToArray();
        PendingRenewalInnerSequence =
          await SendAuthAsync(control, 0x05, token);
        LastAuthRequestUtc = now;
      }

    }

    internal static bool ShouldRestartStalledScope(
      DateTime now, DateTime started, DateTime lastSweep)
    {
      DateTime healthyUntil = lastSweep > started ? lastSweep : started;
      return started != default &&
        now - healthyUntil >= TimeSpan.FromSeconds(25);
    }

    private void ReportAudioDiagnostics(DateTime now)
    {
      if ((now - LastAudioDiagnosticsUtc).TotalSeconds >= 5)
      {
        LastAudioDiagnosticsUtc = now;
        Log.Information(
          "Direct LAN media: streaming={Streaming} audioReady={AudioReady} RX UDP={Received} decoded={Decoded} rejected={Rejected} TX UDP={Transmitted} TX level={TxDbfs:F1}dBFS TX rejected/no CAT PTT={NoPtt} native meter requests={Requests} readbacks={Readbacks} pendingMeter={Meter} CI-V datagrams={CivPackets}",
          IsStreaming, AudioLinkConnected,
          Interlocked.Read(ref AudioRxDatagrams),
          Interlocked.Read(ref AudioRxDecodedFrames),
          Interlocked.Read(ref AudioRxRejectedFrames),
          Interlocked.Read(ref AudioTxDatagrams),
          Volatile.Read(ref LastSentAudioDbfs),
          Interlocked.Read(ref AudioTxRejectedWithoutPtt),
          Interlocked.Read(ref MeterReadRequests),
          Interlocked.Read(ref MeterReadbacks),
          PendingMeter?.ToString() ?? "none", CivPayloadCount);
        Log.Information(
          "Direct LAN TX pacing: frames={Frames} lateTicks={Late} captureQueueOverflows={CaptureOverflow} PCM overflowSamples={Overflow} underrunSilenceSamples={Underrun} PTT interruptions={PttInterruptions} bufferedSamples={Buffered}",
          Interlocked.Read(ref AudioTxFrames),
          Interlocked.Read(ref AudioTxLateTicks),
          Interlocked.Read(ref AudioTxCaptureOverflows),
          Interlocked.Read(ref AudioTxOverflowSamples),
          Interlocked.Read(ref AudioTxPaddedSamples),
          Interlocked.Read(ref AudioTxPttInterruptions),
          Volatile.Read(ref AudioTxBufferedSamples));
        Log.Information(
          "Direct LAN TX levels: microphoneGain={MicGainPercent}% voiceAgc={AgcEnabled} agcGain={AgcGainDb:F1}dB agcFrames={AgcFrames} networkPrebuffer={NetworkBufferMs}ms micCaptureBuffer={CaptureBufferMs}ms jitterPrefill={JitterPrefillMs}ms jitterMaximum={JitterMaximumMs}ms",
          AudioOptions.Transmit.MicrophoneGain,
          AudioOptions.Transmit.Agc.Enabled,
          Volatile.Read(ref LastAgcGainDb),
          Interlocked.Read(ref AgcProcessedFrames),
          AudioOptions.Transmit.PrebufferMs,
          AudioOptions.Transmit.CaptureBufferMs,
          AudioOptions.Transmit.JitterPrefillMs,
          AudioOptions.Transmit.JitterMaximumMs);
        Log.Information(
          "Direct LAN TX heartbeat telemetry (no media reset): confirmed={Confirmed} correlatedPongs={Pongs} lastRemoteUtcTicks={Ticks} replyOverdue={Overdue}",
          AudioHeartbeat.LastRemoteTicks > 0,
          AudioHeartbeat.MatchedReplies,
          AudioHeartbeat.LastRemoteTicks,
          TxAudioStatus.HeartbeatReplyOverdue);
        Log.Information(
          "Direct LAN TX modulation source: {Status}", ModInputState.Description);
        Log.Debug("Direct LAN scope writes sent={Writes}, queued={Queued}",
          Interlocked.Read(ref ScopeControlWritesSent),
          ScopeControlWrites.Reader.Count);
      }

    }

    private async Task PollModInputAsync(
      UdpClient civ, DateTime now, CancellationToken token)
    {
      if (!HasKnownModRegisters || !AudioOptions.Transmit.Enabled ||
          !AudioLinkConnected ||
          (now - LastModInputPollUtc).TotalMilliseconds < 650)
        return;

      // The IC-9700 1A 05 input selection is independent of the microphone
      // PCM/UDP transport. Query both DATA and DATA OFF as well as LAN
      // modulation level so a live PCM meter cannot mask a muted radio input.
      IcomLanModRegister register =
        ModInputState.NextPoll(NextModInputPollIndex++);
      await SendCivDataAsync(civ,
        IcomLanModCivCodec.BuildRead(RadioCivAddress, register, UsesWlanModRegisters), token);
      LastModInputPollUtc = now;
    }

    private async Task PollMetersAsync(
      UdpClient civ, DateTime now, CancellationToken token)
    {
      if (AudioOptions.Meters.Enabled &&
          ExternalMeterReadbackAvailable?.Invoke() != true &&
          (now - LastMeterPollUtc).TotalMilliseconds >=
            Math.Clamp(AudioOptions.Meters.PollIntervalMs, 100, 2000) &&
          (!PendingMeter.HasValue ||
            (now - PendingMeterUtc).TotalMilliseconds >= 800))
      {
        // RX polls S only. During PTT sample PO/ALC more often than SWR,
        // matching the CAT policy without continuously querying TX-only meters.
        IcomMeterKind? next = IcomMeterPollingPolicy.Choose(
          AudioOptions.Meters, IsPttActive?.Invoke() == true,
          NextMeterIndex++);
        if (next.HasValue)
        {
          await SendCivDataAsync(civ,
            IcomMeterCivCodec.BuildRead(RadioCivAddress, next.Value), token);
          Interlocked.Increment(ref MeterReadRequests);
          PendingMeter = next.Value;
          PendingMeterUtc = now;
          LastMeterPollUtc = now;
        }
      }

    }

    private async Task HandleControlPacketAsync(
      UdpClient control,
      byte[] packet,
      CancellationToken token)
    {
      await HandleCommonPacketAsync(
        control,
        isControl: true,
        packet,
        token);

      if (PendingRenewalInnerSequence.HasValue &&
          IsMatchingAuthReply(
            packet,
            ControlLocalSid,
            ControlRemoteSid,
            0x05,
            PendingRenewalInnerSequence.Value,
            PendingRenewalAuthId))
      {
        uint response = BinaryPrimitives.ReadUInt32LittleEndian(
          packet.AsSpan(0x30, 4));

        if (response != 0)
          throw new InvalidOperationException(
            $"Icom radio rejected Direct LAN authentication renewal " +
            $"(0x{response:X8}).");

        AuthId = packet.AsSpan(0x1A, 6).ToArray();
        PendingRenewalInnerSequence = null;
        PendingRenewalAuthId = Array.Empty<byte>();
        LastAuthUtc = DateTime.UtcNow;
        return;
      }

      if (packet.Length == StatusSize &&
          MatchesControlEnvelope(
            packet,
            ControlLocalSid,
            ControlRemoteSid) &&
          packet.AsSpan(0x30, 3).SequenceEqual(
            new byte[] { 0xFF, 0xFF, 0xFF }))
        Publish(
          "Direct Icom LAN: correlated control session reported a media-stream error.");
    }

    private async Task HandleCivPacketAsync(
      UdpClient civ,
      byte[] packet,
      CancellationToken token)
    {
      await HandleCommonPacketAsync(
        civ,
        isControl: false,
        packet,
        token);

      if (packet.Length < 16 ||
          BinaryPrimitives.ReadUInt16LittleEndian(
            packet.AsSpan(4, 2)) != 0 ||
          !MatchesControlEnvelope(packet, CivLocalSid, CivRemoteSid))
        return;

      // Idle and open/close are tracked packets too. Include them in the
      // transport sequence baseline or ordinary keepalives look like loss.
      ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(
        packet.AsSpan(6, 2));
      if (!CivRxSequences.Accept(sequence) ||
          packet.Length < 22 || packet[16] != 0xC1)
        return;

      int declaredLength =
        packet[17] |
        (packet[18] << 8);

      if (declaredLength <= 0 ||
          packet.Length != 21 + declaredLength)
        return;

      CivPayloadCount++;

      byte[] payload = packet
        .AsSpan(21, declaredLength)
        .ToArray();

      // Only the active request and the authenticated radio's address
      // can update a meter; the high-rate 27 00 Scope stream stays independent.
      if (PendingMeter.HasValue)
      {
        for (int offset = 0; offset + 9 <= payload.Length; offset++)
        {
          if (IcomMeterCivCodec.TryParse(
                payload.AsSpan(offset, 9), RadioCivAddress,
                out IcomMeterReading reading) &&
              reading.Kind == PendingMeter.Value)
          {
            PendingMeter = null;
            Interlocked.Increment(ref MeterReadbacks);
            MeterReceived?.Invoke(reading);
            break;
          }
        }
      }
      filterSurvey.Observe(payload, RadioCivAddress, DateTime.UtcNow);
      // Readbacks from the exclusive SkyCAT owner can update diagnostics;
      // only the standalone owner may emit a corrective command.
      await ApplyRadioModReadbackAsync(civ, payload, token);
      CivDataReceived?.Invoke(payload);
    }

    private async Task ApplyRadioModReadbackAsync(
      UdpClient civ, byte[] payload, CancellationToken token)
    {
      if (!HasKnownModRegisters || !AudioOptions.Transmit.Enabled || payload.Length < 10)
        return;

      for (int offset = 0; offset + 10 <= payload.Length; offset++)
      {
        if (payload[offset] != 0xFE ||
            payload[offset + 1] != 0xFE ||
            payload[offset + 4] != 0x1A)
          continue;

        int size = offset + 11 <= payload.Length &&
          payload[offset + 7] == IcomLanModCivCodec.WireRegister(IcomLanModRegister.LanLevel, UsesWlanModRegisters)
          ? 11 : 10;
        if (offset + size > payload.Length ||
            !IcomLanModCivCodec.TryParse(
              payload.AsSpan(offset, size), RadioCivAddress,
              out IcomLanModReading reading, UsesWlanModRegisters))
          continue;

        bool configuredAutoSelect = AudioOptions.Transmit.AutoSelectLanModInput;
        // Merely opening the spectrum/RX session must not silently disable
        // the front-panel microphone. Apply automatic LAN MOD switching only
        // while SkyRoof is actually streaming TX audio with CAT PTT asserted.
        long lastSentTicks = Interlocked.Read(ref LastSentAudioTicks);
        bool streamingPcTx = IcomLanModInputState.ShouldAutoSelect(
          configuredAutoSelect && ExternalCatPipeName == null, IsPttActive?.Invoke() == true,
          lastSentTicks, DateTime.UtcNow.Ticks);
        ModInputState.Apply(reading, configuredAutoSelect);
        if (ModInputState.TryGetCorrection(reading, streamingPcTx,
              out IcomLanModRegister register))
        {
          await SendCivDataAsync(civ,
            IcomLanModCivCodec.BuildSourceWrite(
              RadioCivAddress, register, IcomLanModCivCodec.NetworkSource(UsesWlanModRegisters), UsesWlanModRegisters),
            token);
          Log.Information(
            "Direct LAN TX auto-selected network modulation for {Model} {Register}; " +
            "awaiting independent CI-V readback (not proof of RF output)",
            ExpectedScopeProfile.Model, register);
        }
      }
    }

    private static IcomMeterKind[] EnabledMeters(IcomDirectLanMeterSettings options)
    {
      var kinds = new List<IcomMeterKind>(4);
      if (options.S) kinds.Add(IcomMeterKind.S);
      if (options.Power) kinds.Add(IcomMeterKind.Power);
      if (options.Alc) kinds.Add(IcomMeterKind.Alc);
      if (options.Swr) kinds.Add(IcomMeterKind.Swr);
      return kinds.ToArray();
    }

    private async Task HandleCommonPacketAsync(
      UdpClient client,
      bool isControl,
      byte[] packet,
      CancellationToken token)
    {
      if (packet.Length < 16)
        return;

      ushort type = BinaryPrimitives.ReadUInt16LittleEndian(
        packet.AsSpan(4, 2));

      if (packet.Length == 21 && type == 0x0007)
      {
        if (packet[16] == 0x00)
        {
          ushort seq = BinaryPrimitives.ReadUInt16LittleEndian(
            packet.AsSpan(6, 2));
          byte[] replyId = packet.AsSpan(17, 4).ToArray();

          await SendPingAsync(
            client,
            isControl,
            seq,
            replyId,
            token);
        }

        return;
      }

      if (type != 0x0001)
        return;

      if (packet.Length == 16)
      {
        ushort seq = BinaryPrimitives.ReadUInt16LittleEndian(
          packet.AsSpan(6, 2));
        await RetransmitAsync(
          client,
          isControl,
          seq,
          seq,
          token);
        return;
      }

      for (int offset = 16;
           offset + 3 < packet.Length;
           offset += 4)
      {
        ushort first = BinaryPrimitives.ReadUInt16LittleEndian(
          packet.AsSpan(offset, 2));
        ushort last = BinaryPrimitives.ReadUInt16LittleEndian(
          packet.AsSpan(offset + 2, 2));

        await RetransmitAsync(
          client,
          isControl,
          first,
          last,
          token);
      }
    }

    private async Task StartCommonHandshakeAsync(
      UdpClient client,
      bool isControl,
      CancellationToken token)
    {
      uint localSid = isControl
        ? ControlLocalSid
        : CivLocalSid;

      await SendRawAsync(
        client,
        BuildControlPacket(
          0x0003,
          0,
          localSid,
          0),
        isControl,
        tracked: false,
        token);
      await SendRawAsync(
        client,
        BuildControlPacket(
          0x0003,
          0,
          localSid,
          0),
        isControl,
        tracked: false,
        token);

      byte[] here = await ReceiveMatchingAsync(
        client,
        packet =>
          packet.Length == 16 &&
          BinaryPrimitives.ReadUInt16LittleEndian(
            packet.AsSpan(4, 2)) == 0x0004 &&
          BinaryPrimitives.ReadUInt32BigEndian(
            packet.AsSpan(12, 4)) == localSid,
        TimeSpan.FromSeconds(2),
        token, isControl ? "control greeting" : "CI-V greeting");

      uint remoteSid = BinaryPrimitives.ReadUInt32BigEndian(
        here.AsSpan(8, 4));

      if (remoteSid == 0)
        throw new InvalidDataException(
          "Icom LAN handshake returned an invalid remote session ID.");

      if (isControl)
        ControlRemoteSid = remoteSid;
      else
        CivRemoteSid = remoteSid;

      byte[] ready = BuildControlPacket(
        0x0006,
        1,
        localSid,
        remoteSid);

      await SendRawAsync(
        client,
        ready,
        isControl,
        tracked: false,
        token);
      await SendRawAsync(
        client,
        ready,
        isControl,
        tracked: false,
        token);

      _ = await ReceiveMatchingAsync(
        client,
        packet =>
          packet.Length == 16 &&
          BinaryPrimitives.ReadUInt16LittleEndian(
            packet.AsSpan(4, 2)) == 0x0006 &&
          BinaryPrimitives.ReadUInt32BigEndian(
            packet.AsSpan(8, 4)) == remoteSid &&
          BinaryPrimitives.ReadUInt32BigEndian(
            packet.AsSpan(12, 4)) == localSid,
        TimeSpan.FromSeconds(2),
        token, isControl ? "control ready" : "CI-V ready");
    }

    private async Task<(ushort InnerSequence, ushort TokenRequest)> SendLoginAsync(
      UdpClient control,
      CancellationToken token)
    {
      ushort innerSequence = AuthInnerSeq++;

      Span<byte> requestBytes = stackalloc byte[2];
      RandomNumberGenerator.Fill(requestBytes);
      ushort tokenRequest =
        BinaryPrimitives.ReadUInt16LittleEndian(requestBytes);
      if (tokenRequest == 0)
        tokenRequest = 1;

      byte[] packet = BuildLoginPacket(
        ControlLocalSid,
        ControlRemoteSid,
        innerSequence,
        tokenRequest,
        Username,
        Password,
        ClientName);

      await SendTrackedAsync(
        control,
        isControl: true,
        packet,
        token);

      return (innerSequence, tokenRequest);
    }

    private async Task<ushort> SendAuthAsync(
      UdpClient control,
      byte kind,
      CancellationToken token)
    {
      ushort innerSequence = AuthInnerSeq++;

      byte[] packet = BuildAuthPacket(
        ControlLocalSid,
        ControlRemoteSid,
        innerSequence,
        kind,
        AuthId);

      await SendTrackedAsync(
        control,
        isControl: true,
        packet,
        token);

      return innerSequence;
    }

    private async Task<ushort> SendStreamRequestAsync(
      UdpClient control,
      int localCivPort,
      int localAudioPort,
      CancellationToken token)
    {
      ushort innerSequence = AuthInnerSeq++;

      byte[] packet = BuildStreamRequestPacket(
        ControlLocalSid,
        ControlRemoteSid,
        innerSequence,
        AuthId,
        RadioName,
        Username,
        RadioCommonCapability,
        RadioGuid,
        RadioMacAddress,
        RadioRxSampleCapabilities,
        localCivPort,
        localAudioPort,
        (byte)AudioOptions.Receive.Codec,
        NegotiatedRxRate,
        (byte)AudioOptions.Transmit.Codec,
        NegotiatedTxRate,
        (uint)Math.Clamp(AudioOptions.Transmit.PrebufferMs, 20, 500),
        rxEnabled: AudioOptions.Receive.Enabled);

      await SendTrackedAsync(
        control,
        isControl: true,
        packet,
        token);

      return innerSequence;
    }

    internal static byte[] BuildLoginPacket(
      uint localSid,
      uint remoteSid,
      ushort innerSequence,
      ushort tokenRequest,
      string username,
      string password,
      string clientName)
    {
      byte[] packet = new byte[LoginSize];
      BinaryPrimitives.WriteUInt32LittleEndian(
        packet.AsSpan(0, 4),
        LoginSize);
      WriteSid(packet, 8, localSid);
      WriteSid(packet, 12, remoteSid);

      BinaryPrimitives.WriteUInt32BigEndian(
        packet.AsSpan(0x10, 4),
        LoginSize - 0x10);
      packet[0x14] = 0x01;
      packet[0x15] = 0x00;
      BinaryPrimitives.WriteUInt16BigEndian(
        packet.AsSpan(0x16, 2),
        innerSequence);
      BinaryPrimitives.WriteUInt16LittleEndian(
        packet.AsSpan(0x1A, 2),
        tokenRequest);

      EncodePasscode(username).CopyTo(packet, 0x40);
      EncodePasscode(password).CopyTo(packet, 0x50);
      WriteAsciiZ(
        packet.AsSpan(0x60, 16),
        NormalizeClientName(clientName));
      return packet;
    }

    internal static byte[] BuildAuthPacket(
      uint localSid,
      uint remoteSid,
      ushort innerSequence,
      byte kind,
      ReadOnlySpan<byte> authId)
    {
      if (authId.Length != 6)
        throw new ArgumentException(
          "Icom LAN authentication ID must be exactly 6 bytes.",
          nameof(authId));

      byte[] packet = new byte[AuthSize];
      BinaryPrimitives.WriteUInt32LittleEndian(
        packet.AsSpan(0, 4),
        AuthSize);
      WriteSid(packet, 8, localSid);
      WriteSid(packet, 12, remoteSid);

      BinaryPrimitives.WriteUInt32BigEndian(
        packet.AsSpan(0x10, 4),
        AuthSize - 0x10);
      packet[0x14] = 0x01;
      packet[0x15] = kind;
      BinaryPrimitives.WriteUInt16BigEndian(
        packet.AsSpan(0x16, 2),
        innerSequence);
      authId.CopyTo(packet.AsSpan(0x1A, 6));
      return packet;
    }

    internal static byte[] BuildStreamRequestPacket(
      uint localSid,
      uint remoteSid,
      ushort innerSequence,
      ReadOnlySpan<byte> authId,
      string radioName,
      string username,
      ushort commonCapability,
      ReadOnlySpan<byte> radioGuid,
      ReadOnlySpan<byte> radioMac,
      ushort rxSampleCapabilities,
      int localCivPort,
      int localAudioPort,
      byte rxCodec = Lpcm16MonoCodec,
      uint rxSampleRate = 0,
      byte txCodec = 0,
      uint txSampleRate = 0,
      uint txBufferMs = 0,
      bool rxEnabled = true)
    {
      if (authId.Length != 6)
        throw new ArgumentException(
          "Icom LAN authentication ID must be exactly 6 bytes.",
          nameof(authId));
      if (radioGuid.Length != 16)
        throw new ArgumentException(
          "Icom LAN radio GUID must be exactly 16 bytes.",
          nameof(radioGuid));
      if (radioMac.Length != 6)
        throw new ArgumentException(
          "Icom LAN radio MAC must be exactly 6 bytes.",
          nameof(radioMac));

      byte[] packet = new byte[ConnInfoSize];
      BinaryPrimitives.WriteUInt32LittleEndian(
        packet.AsSpan(0, 4),
        ConnInfoSize);
      WriteSid(packet, 8, localSid);
      WriteSid(packet, 12, remoteSid);

      BinaryPrimitives.WriteUInt32BigEndian(
        packet.AsSpan(0x10, 4),
        ConnInfoSize - 0x10);
      packet[0x14] = 0x01;
      packet[0x15] = 0x03;
      BinaryPrimitives.WriteUInt16BigEndian(
        packet.AsSpan(0x16, 2),
        innerSequence);
      authId.CopyTo(packet.AsSpan(0x1A, 6));

      if (commonCapability == MacIdentityCapability)
      {
        BinaryPrimitives.WriteUInt16BigEndian(
          packet.AsSpan(0x27, 2),
          MacIdentityCapability);
        radioMac.CopyTo(packet.AsSpan(0x2A, 6));
      }
      else
      {
        radioGuid.CopyTo(packet.AsSpan(0x20, 16));
      }

      WriteAsciiZ(packet.AsSpan(0x40, 32), radioName);
      EncodePasscode(username).CopyTo(packet, 0x60);

      // Legacy test callers retain receive-only default negotiation.
      uint receiveSampleRate = !rxEnabled ? 0
        : rxSampleRate != 0 ? rxSampleRate
        : SelectReceiveSampleRate(rxSampleCapabilities);
      bool receiveAudio = receiveSampleRate != 0;
      bool transmitAudio = txSampleRate != 0;

      packet[0x70] = receiveAudio ? (byte)0x01 : (byte)0x00;
      packet[0x71] = transmitAudio ? (byte)0x01 : (byte)0x00;
      packet[0x72] = receiveAudio ? rxCodec : (byte)0x00;
      packet[0x73] = transmitAudio ? txCodec : (byte)0x00;

      BinaryPrimitives.WriteUInt32BigEndian(
        packet.AsSpan(0x74, 4), receiveSampleRate);
      BinaryPrimitives.WriteUInt32BigEndian(
        packet.AsSpan(0x78, 4), txSampleRate);
      BinaryPrimitives.WriteUInt32BigEndian(
        packet.AsSpan(0x7C, 4),
        checked((uint)localCivPort));
      BinaryPrimitives.WriteUInt32BigEndian(
        packet.AsSpan(0x80, 4),
        checked((uint)localAudioPort));
      BinaryPrimitives.WriteUInt32BigEndian(
        packet.AsSpan(0x84, 4), txBufferMs);
      packet[0x88] = 0x01;
      return packet;
    }

    internal static uint SelectReceiveSampleRate(
      ushort capabilityMask)
    {
      // Prefer the 48 kHz LPCM path verified on the IC-9700, then fall back
      // only to rates explicitly advertised by the RS-BA1 capability bit set.
      if ((capabilityMask & 0x0008) != 0) return 48000;
      if ((capabilityMask & 0x0004) != 0) return 32000;
      if ((capabilityMask & 0x0002) != 0) return 16000;
      if ((capabilityMask & 0x0080) != 0) return 12000;
      if ((capabilityMask & 0x0040) != 0) return 44100;
      if ((capabilityMask & 0x0020) != 0) return 22050;
      if ((capabilityMask & 0x0010) != 0) return 11025;
      if ((capabilityMask & 0x0001) != 0) return 8000;
      return 0;
    }

    internal static uint ChooseSampleRate(
      IcomLanAudioSampleRate requested, ushort advertised)
    {
      int value = (int)requested;
      ushort bit = value switch
      {
        48000 => 0x0008,
        32000 => 0x0004,
        16000 => 0x0002,
        12000 => 0x0080,
        44100 => 0x0040,
        22050 => 0x0020,
        11025 => 0x0010,
        8000 => 0x0001,
        _ => (ushort)0
      };
      return bit != 0 && (advertised & bit) != 0
        ? (uint)value : SelectReceiveSampleRate(advertised);
    }

    private async Task SendOpenCloseAsync(
      UdpClient civ,
      bool close,
      CancellationToken token)
    {
      byte[] packet = new byte[22];
      packet[0] = 0x16;

      WriteSid(packet, 8, CivLocalSid);
      WriteSid(packet, 12, CivRemoteSid);

      packet[16] = 0xC0;
      packet[17] = 0x01;
      packet[19] = (byte)(CivInnerSeq >> 8);
      packet[20] = (byte)CivInnerSeq;
      packet[21] = close
        ? (byte)0x00
        : (byte)0x05;

      CivInnerSeq++;

      await SendTrackedAsync(
        civ,
        isControl: false,
        packet,
        token);
    }

    private async Task SendScopeConfigurationAsync(
      UdpClient civ,
      CancellationToken token)
    {
      // Direct LAN periodically reasserts only the minimum commands needed
      // to keep scope waveform output alive. Do not force MAIN/SUB sweep speed
      // (or any other operator scope preference) from the transport layer.
      byte[][] commands = BuildScopeEnableCommands(RadioCivAddress);

      foreach (byte[] command in commands)
      {
        await SendCivDataAsync(
          civ,
          command,
          token);

        await Task.Delay(8, token);
      }

      LastScopeCommandUtc = DateTime.UtcNow;
    }

    // Preserves the authenticated device's actual CI-V address, including
    // operator-customized addresses. It does not assume IC-9700 0xA2.
    internal static byte[][] BuildScopeEnableCommands(byte civAddress) =>
    [
      [0xFE, 0xFE, civAddress, 0xE0, 0x27, 0x10, 0x01, 0xFD],
      [0xFE, 0xFE, civAddress, 0xE0, 0x27, 0x11, 0x01, 0xFD]
    ];

    internal static byte[][] BuildFastSweepCommands(
      byte civAddress, int receiverCount) =>
      Enumerable.Range(0, receiverCount)
        .Select(index => new byte[]
        {
          0xFE, 0xFE, civAddress, 0xE0, 0x27, 0x1A,
          (byte)index, 0x00, 0xFD
        })
        .ToArray();

    private async Task SendCivDataAsync(
      UdpClient civ,
      byte[] data,
      CancellationToken token)
    {
      byte[] packet = new byte[21 + data.Length];

      BinaryPrimitives.WriteUInt32LittleEndian(
        packet.AsSpan(0, 4),
        (uint)packet.Length);

      WriteSid(packet, 8, CivLocalSid);
      WriteSid(packet, 12, CivRemoteSid);

      packet[16] = 0xC1;
      BinaryPrimitives.WriteUInt16LittleEndian(
        packet.AsSpan(17, 2),
        (ushort)data.Length);
      BinaryPrimitives.WriteUInt16BigEndian(
        packet.AsSpan(19, 2),
        CivInnerSeq++);

      data.CopyTo(packet, 21);

      await SendTrackedAsync(
        civ,
        isControl: false,
        packet,
        token);
    }

    private async Task SendIdleAsync(
      UdpClient client,
      bool isControl,
      CancellationToken token)
    {
      uint localSid = isControl
        ? ControlLocalSid
        : CivLocalSid;
      uint remoteSid = isControl
        ? ControlRemoteSid
        : CivRemoteSid;

      byte[] packet = BuildControlPacket(
        0x0000,
        0,
        localSid,
        remoteSid);

      await SendTrackedAsync(
        client,
        isControl,
        packet,
        token);
    }

    private async Task SendPingAsync(
      UdpClient client,
      bool isControl,
      ushort sequence,
      byte[]? replyId,
      CancellationToken token)
    {
      uint localSid = isControl
        ? ControlLocalSid
        : CivLocalSid;
      uint remoteSid = isControl
        ? ControlRemoteSid
        : CivRemoteSid;

      byte[] packet = new byte[21];
      packet[0] = 0x15;
      packet[4] = 0x07;
      BinaryPrimitives.WriteUInt16LittleEndian(
        packet.AsSpan(6, 2),
        sequence);
      WriteSid(packet, 8, localSid);
      WriteSid(packet, 12, remoteSid);

      if (replyId == null)
      {
        packet[16] = 0x00;
        packet[17] = RandomNumberGenerator.GetBytes(1)[0];
        packet[18] = (byte)PingInnerSeq;
        packet[19] = (byte)(PingInnerSeq >> 8);
        packet[20] = 0x06;
        PingInnerSeq++;
      }
      else
      {
        packet[16] = 0x01;
        replyId.AsSpan(0, Math.Min(4, replyId.Length))
          .CopyTo(packet.AsSpan(17, 4));
      }

      await SendRawAsync(
        client,
        packet,
        isControl,
        tracked: false,
        token);
    }

    private async Task SendTrackedAsync(
      UdpClient client,
      bool isControl,
      byte[] packet,
      CancellationToken token)
    {
      ushort sequence = isControl
        ? ControlOuterSeq++
        : CivOuterSeq++;

      BinaryPrimitives.WriteUInt16LittleEndian(
        packet.AsSpan(6, 2),
        sequence);

      RememberTx(
        isControl,
        sequence,
        packet);

      await SendRawAsync(
        client,
        packet,
        isControl,
        tracked: true,
        token);
    }

    private async Task SendRawAsync(
      UdpClient client,
      byte[] packet,
      bool isControl,
      bool tracked,
      CancellationToken token)
    {
      SemaphoreSlim gate = isControl
        ? ControlSendLock
        : CivSendLock;

      await gate.WaitAsync(token);
      try
      {
        await client.SendAsync(
          packet,
          token);
      }
      finally
      {
        gate.Release();
      }
    }

    private void RememberTx(
      bool isControl,
      ushort sequence,
      byte[] packet)
    {
      Dictionary<ushort, byte[]> history =
        isControl
          ? ControlTxHistory
          : CivTxHistory;
      Queue<ushort> order =
        isControl
          ? ControlTxOrder
          : CivTxOrder;

      history[sequence] = packet.ToArray();
      order.Enqueue(sequence);

      while (order.Count > 256)
      {
        ushort old = order.Dequeue();
        history.Remove(old);
      }
    }

    private async Task RetransmitAsync(
      UdpClient client,
      bool isControl,
      ushort first,
      ushort last,
      CancellationToken token)
    {
      Dictionary<ushort, byte[]> history =
        isControl
          ? ControlTxHistory
          : CivTxHistory;

      ushort current = first;

      for (int count = 0; count < 64; count++)
      {
        if (history.TryGetValue(
              current,
              out byte[]? packet))
        {
          await SendRawAsync(
            client,
            packet,
            isControl,
            tracked: false,
            token);
        }
        else
        {
          uint localSid = isControl
            ? ControlLocalSid
            : CivLocalSid;
          uint remoteSid = isControl
            ? ControlRemoteSid
            : CivRemoteSid;

          byte[] idle = BuildControlPacket(
            0x0000,
            current,
            localSid,
            remoteSid);

          await SendRawAsync(
            client,
            idle,
            isControl,
            tracked: false,
            token);
        }

        if (current == last)
          break;

        current++;
      }
    }

    private static byte[] BuildControlPacket(
      ushort type,
      ushort sequence,
      uint localSid,
      uint remoteSid)
    {
      byte[] packet = new byte[16];
      packet[0] = 0x10;

      BinaryPrimitives.WriteUInt16LittleEndian(
        packet.AsSpan(4, 2),
        type);
      BinaryPrimitives.WriteUInt16LittleEndian(
        packet.AsSpan(6, 2),
        sequence);

      WriteSid(packet, 8, localSid);
      WriteSid(packet, 12, remoteSid);
      return packet;
    }

    private static async Task<byte[]> ReceiveMatchingAsync(
      UdpClient client,
      Func<byte[], bool> predicate,
      TimeSpan timeout,
      CancellationToken token,
      string phase = "handshake")
    {
      DateTime deadline = DateTime.UtcNow + timeout;

      while (DateTime.UtcNow < deadline)
      {
        TimeSpan remaining = deadline - DateTime.UtcNow;
        byte[] packet = await ReceiveOneAsync(
          client,
          remaining,
          token);

        if (packet.Length == 0)
          break;

        if (predicate(packet))
          return packet;
      }

      throw new TimeoutException(
        $"Timed out waiting for Icom LAN {phase} reply.");
    }

    private static async Task<byte[]> ReceiveOneAsync(
      UdpClient client,
      TimeSpan timeout,
      CancellationToken token)
    {
      using var timeoutCts =
        CancellationTokenSource.CreateLinkedTokenSource(token);
      timeoutCts.CancelAfter(timeout);

      try
      {
        UdpReceiveResult result =
          await client.ReceiveAsync(timeoutCts.Token);
        return result.Buffer;
      }
      catch (OperationCanceledException)
        when (!token.IsCancellationRequested)
      {
        return Array.Empty<byte>();
      }
    }

    private async Task<uint> StartAudioHandshakeAsync(
      UdpClient audio, CancellationToken token)
    {
      byte[] probe = BuildControlPacket(0x0003, 0, AudioLocalSid, 0);
      await SendRawAsync(audio, probe, false, false, token);
      await SendRawAsync(audio, probe, false, false, token);

      byte[] here = await ReceiveMatchingAsync(
        audio,
        packet => packet.Length == 16 &&
          BinaryPrimitives.ReadUInt16LittleEndian(
            packet.AsSpan(4, 2)) == 0x0004 &&
          BinaryPrimitives.ReadUInt32BigEndian(
            packet.AsSpan(12, 4)) == AudioLocalSid,
        TimeSpan.FromSeconds(2), token, "audio greeting");

      uint remoteSid = BinaryPrimitives.ReadUInt32BigEndian(
        here.AsSpan(8, 4));
      if (remoteSid == 0)
        throw new InvalidDataException(
          "Icom LAN audio handshake returned an invalid remote SID.");

      byte[] ready = BuildControlPacket(
        0x0006, 1, AudioLocalSid, remoteSid);
      await SendRawAsync(audio, ready, false, false, token);
      await SendRawAsync(audio, ready, false, false, token);
      _ = await ReceiveMatchingAsync(
        audio,
        packet => packet.Length == 16 &&
          BinaryPrimitives.ReadUInt16LittleEndian(
            packet.AsSpan(4, 2)) == 0x0006 &&
          BinaryPrimitives.ReadUInt32BigEndian(
            packet.AsSpan(8, 4)) == remoteSid &&
          BinaryPrimitives.ReadUInt32BigEndian(
            packet.AsSpan(12, 4)) == AudioLocalSid,
        TimeSpan.FromSeconds(2), token, "audio ready");

      return remoteSid;
    }

    private async Task DrainAudioAsync(
      UdpClient audio,
      int sampleRate,
      CancellationToken token)
    {
      while (!token.IsCancellationRequested)
      {
        try
        {
          // Audio has its own independent keepalive cycle. A muted or
          // squelched receiver must not silently expire the UDP session.
          using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
          timeout.CancelAfter(TimeSpan.FromSeconds(5));
          UdpReceiveResult received;
          try
          {
            received = await audio.ReceiveAsync(timeout.Token);
          }
          catch (OperationCanceledException) when (!token.IsCancellationRequested)
          {
            // KeepAudioAliveAsync independently pings every 100 ms.
            continue;
          }

          await ProcessAudioDatagramAsync(audio, sampleRate, received.Buffer, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
          break;
        }
        catch (SocketException ex)
        {
          if (!token.IsCancellationRequested)
            Log.Warning(ex, "Icom LAN audio socket stopped");
          break;
        }
        catch (Exception ex)
        {
          // An invalid/closed audio endpoint should never form a hot loop
          // or bring down the independently authenticated CAT/Scope session.
          Log.Warning(ex, "Icom LAN audio receive failed");
          break;
        }
      }
    }

    private async Task ProcessAudioDatagramAsync(
      UdpClient audio, int sampleRate, byte[] packet,
      CancellationToken token)
    {
      if (packet.Length > IcomLanLpcmAudioCodec.HeaderBytes)
        Interlocked.Increment(ref AudioRxDatagrams);

      if (packet.Length == 21 &&
          BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(4, 2)) == 0x0007)
      {
        bool confirmed = AudioHeartbeat.Observe(
          packet, AudioLocalSid, AudioRemoteSid, DateTime.UtcNow.Ticks);
        if (confirmed && packet[16] == 0x00)
        {
          byte[] reply = packet.ToArray();
          reply[16] = 0x01;
          WriteSid(reply, 8, AudioLocalSid);
          WriteSid(reply, 12, AudioRemoteSid);
          await SendAudioRawAsync(audio, reply, token);
        }
        return;
      }

      if (packet.Length == 16 &&
          BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(4, 2)) == 0x0005 &&
          MatchesControlEnvelope(packet, AudioLocalSid, AudioRemoteSid))
        throw new IOException("Radio explicitly disconnected the authenticated audio UDP stream.");
          if (packet.Length == 16 &&
              BinaryPrimitives.ReadUInt16LittleEndian(
                packet.AsSpan(4, 2)) == 0x0001 &&
              MatchesControlEnvelope(packet, AudioLocalSid, AudioRemoteSid))
          {
            if (AudioOptions.RetransmitAudio)
            {
              ushort requested = BinaryPrimitives.ReadUInt16LittleEndian(
                packet.AsSpan(6, 2));
              byte[]? original;
              lock (AudioHistoryLock)
                AudioTxHistory.TryGetValue(requested, out original);
              if (original != null && IsPttActive?.Invoke() == true)
                await SendAudioRawAsync(audio, original, token);
            }
            return;
          }

          if (sampleRate <= 0 || !AudioOptions.Receive.Enabled ||
              packet.Length <= IcomLanLpcmAudioCodec.HeaderBytes)
            return;

          if (IcomLanLpcmAudioCodec.TryDecode(
                packet, AudioRemoteSid, AudioLocalSid,
                AudioOptions.Receive.Codec, out var pcm))
          {
            if (Interlocked.Increment(ref AudioRxDecodedFrames) == 1)
            {
              double rms = Math.Sqrt(pcm.Samples
                .Select(v => (double)v * v).Average());
              Log.Information(
                "Direct LAN first decoded RX audio: samples={Count}, RMS={Rms:F4}, codec={Codec}, sampleRate={Rate}",
                pcm.Samples.Length, rms, AudioOptions.Receive.Codec, sampleRate);
            }

            try
            {
              AudioFrameReceived?.Invoke(sampleRate, pcm);
            }
            catch (Exception ex)
            {
              Log.Warning(ex, "Icom LAN audio consumer rejected a PCM frame");
            }
          }
          else
          {
            long rejected = Interlocked.Increment(ref AudioRxRejectedFrames);
            if (rejected <= 3 || rejected % 500 == 0)
              Log.Warning(
                "Direct LAN rejected RX UDP audio framing: frame={Size}, type={Type}, ident=0x{Ident:X4}, declaredLength={Declared}, actualPayload={Payload}, remoteSidMatches={SenderMatch}, localSidMatches={ReceiverMatch}, codec={Codec}, rejectedCount={Rejected}",
                packet.Length,
                BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(4, 2)),
                BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(16, 2)),
                BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(22, 2)),
                packet.Length - IcomLanLpcmAudioCodec.HeaderBytes,
                BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(8, 4)) == AudioRemoteSid,
                BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(12, 4)) == AudioLocalSid,
                AudioOptions.Receive.Codec, rejected);
          }
    }

    private async Task TransmitAudioAsync(
      UdpClient audio, CancellationToken token)
    {
      // WASAPI callbacks are not a transmission clock. Send exactly one
      // 20-ms PCM frame per tick, splitting it at the Icom 1364-byte UDP
      // payload limit. A bounded 60-ms prefill handles Windows jitter;
      // temporary microphone starvation is sent as silence, not a UDP gap.
      int prefill = Math.Clamp(AudioOptions.Transmit.JitterPrefillMs, 0, 250);
      int maximum = Math.Clamp(
        AudioOptions.Transmit.JitterMaximumMs, Math.Max(60, prefill), 500);
      var pcm = new IcomLanTxAudioPacerBuffer(
        (int)NegotiatedTxRate, prefill, maximum);
      var voiceAgc = new IcomLanTxVoiceAgc();
      bool wasKeyed = false;
      long lastTick = 0;
      using var clock = new PeriodicTimer(TimeSpan.FromMilliseconds(20));

      while (await clock.WaitForNextTickAsync(token))
      {
        long tick = System.Diagnostics.Stopwatch.GetTimestamp();
        if (lastTick != 0 &&
            System.Diagnostics.Stopwatch.GetElapsedTime(lastTick, tick) >
              TimeSpan.FromMilliseconds(30))
          Interlocked.Increment(ref AudioTxLateTicks);
        lastTick = tick;

        // A locally disabled TX endpoint must not continue emitting
        // silent UDP audio during PTT. Keep the negotiated media grant so
        // TX can be re-enabled without restarting the CI-V/scope session.
        bool keyed = AudioOptions.Transmit.Enabled &&
          IsStreaming && IsPttActive?.Invoke() == true;
        if (!keyed)
        {
          RetireDigitalWaveformOnRx();
          if (wasKeyed)
            Interlocked.Increment(ref AudioTxPttInterruptions);
          wasKeyed = false;
          pcm.Reset();
          voiceAgc.Reset();
          Volatile.Write(ref LastAgcGainDb, 0);
          while (TxAudio.Reader.TryRead(out _)) { }
          Volatile.Write(ref AudioTxBufferedSamples, 0);
          continue;
        }
        wasKeyed = true;
        if (await TrySendDigitalFrameAsync(audio, pcm, voiceAgc, token)) continue;

        long previousOverflow = pcm.OverflowSamples;
        while (TxAudio.Reader.TryRead(out float[]? captured))
          pcm.Push(captured);

        long previousUnderrun = pcm.UnderrunSamples;
        float[] frame = pcm.NextFrame();
        Interlocked.Add(ref AudioTxPaddedSamples,
          pcm.UnderrunSamples - previousUnderrun);
        Interlocked.Add(ref AudioTxOverflowSamples,
          pcm.OverflowSamples - previousOverflow);
        Volatile.Write(ref AudioTxBufferedSamples, pcm.BufferedSamples);
        Interlocked.Increment(ref AudioTxFrames);

        await SendTxPcmFrameAsync(audio, frame, voiceAgc, token);
      }
    }

    private void RetireDigitalWaveformOnRx()
    {
      var current = Volatile.Read(ref digitalWaveform);
      if (current == null) return;
      current.PttLost();
      if (current.IsDisposed && IsPttActive?.Invoke() != true)
        Interlocked.CompareExchange(ref digitalWaveform, null, current);
    }

    private async Task<bool> TrySendDigitalFrameAsync(UdpClient audio,
      IcomLanTxAudioPacerBuffer voice, IcomLanTxVoiceAgc agc, CancellationToken token)
    {
      var current = Volatile.Read(ref digitalWaveform);
      if (current == null) return false;
      voice.Reset();
      agc.Reset();
      while (TxAudio.Reader.TryRead(out _)) { }
      float[] frame = current.NextFrame();
      Interlocked.Increment(ref AudioTxFrames);
      if (await SendTxPcmFrameAsync(audio, frame, agc, token, digital: true))
        current.ConfirmFrame();
      else current.PttLost();
      return true;
    }

    private async Task<bool> SendTxPcmFrameAsync(
      UdpClient audio, float[] frame,
      IcomLanTxVoiceAgc agc, CancellationToken token, bool digital = false)
    {
      float gain = digital ? 1f : Math.Clamp(
        AudioOptions.Transmit.MicrophoneGain, 0, 200) / 100f;
      bool useAgc = !digital && AudioOptions.Transmit.Agc.Enabled;
      // When the AGC is active, preserve pre-AGC peaks above full scale
      // until the AGC limiter has a chance to attenuate them. Clamping
      // before the AGC would irreversibly distort a 200% mic-gain peak.
      double energy = ScaleTxPcm(frame, gain, clip: !useAgc);
      if (useAgc)
      {
        agc.Process(frame, AudioOptions.Transmit.Agc);
        energy = PcmEnergy(frame);
        Volatile.Write(ref LastAgcGainDb, agc.GainDb);
        Interlocked.Increment(ref AgcProcessedFrames);
      }
      int bytesPerSample = AudioOptions.Transmit.Codec ==
        IcomLanAudioCodec.Lpcm16Mono ? 2 : 1;
      int maxSamples = 1364 / bytesPerSample;

      // All parts of a 20-ms frame use consecutive UDP sequences.
      for (int offset = 0; offset < frame.Length; offset += maxSamples)
      {
        if (!IsStreaming || IsPttActive?.Invoke() != true) return false;
        int length = Math.Min(maxSamples, frame.Length - offset);
        ushort sequence = AudioOuterSeq++;
        byte[] datagram = IcomLanLpcmAudioCodec.EncodeTransmit(
          frame.AsSpan(offset, length), AudioLocalSid, AudioRemoteSid,
          sequence, AudioPayloadSeq++, AudioOptions.Transmit.Codec);

        if (AudioOptions.RetransmitAudio)
        {
          lock (AudioHistoryLock)
          {
            AudioTxHistory[sequence] = datagram;
            AudioTxOrder.Enqueue(sequence);
            while (AudioTxOrder.Count > 256)
              AudioTxHistory.Remove(AudioTxOrder.Dequeue());
          }
        }

        await SendAudioRawAsync(audio, datagram, token);
        Interlocked.Increment(ref AudioTxDatagrams);
      }

      double rms = Math.Sqrt(energy / frame.Length);
      Volatile.Write(ref LastSentAudioDbfs,
        rms > 0 ? 20 * Math.Log10(rms) : -120);
      Interlocked.Exchange(ref LastSentAudioTicks, DateTime.UtcNow.Ticks);
      return true;
    }

    internal static double ScaleTxPcm(
      Span<float> frame, float gain, bool clip = true)
    {
      double energy = 0;
      foreach (ref float sample in frame)
      {
        float amplified = sample * gain;
        sample = clip ? Math.Clamp(amplified, -1f, 1f) : amplified;
        energy += (double)sample * sample;
      }
      return energy;
    }

    private static double PcmEnergy(ReadOnlySpan<float> frame)
    {
      double energy = 0;
      foreach (float sample in frame)
        energy += sample * (double)sample;
      return energy;
    }

    private async Task SendAudioRawAsync(
      UdpClient audio, byte[] datagram, CancellationToken token)
    {
      await AudioSendLock.WaitAsync(token);
      try { await audio.SendAsync(datagram, token); }
      finally { AudioSendLock.Release(); }
    }

    private async Task KeepAudioAliveAsync(
      UdpClient audio, CancellationToken token)
    {
      // Icom UDP audio uses an independent ping clock. Five-second receive
      // timeout pings are too sparse for the real radio's media watchdog.
      using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
      try
      {
        while (await timer.WaitForNextTickAsync(token))
          await SendAudioPingAsync(audio, token);
      }
      catch (OperationCanceledException) when (token.IsCancellationRequested) { }
      catch (ObjectDisposedException) when (token.IsCancellationRequested) { }
    }

    private async Task SendAudioPingAsync(
      UdpClient audio, CancellationToken token)
    {
      byte[] ping = new byte[21];
      BinaryPrimitives.WriteUInt32LittleEndian(ping.AsSpan(0, 4), 21);
      BinaryPrimitives.WriteUInt16LittleEndian(ping.AsSpan(4, 2), 0x0007);
      BinaryPrimitives.WriteUInt16LittleEndian(
        ping.AsSpan(6, 2), AudioPingSeq++);
      WriteSid(ping, 8, AudioLocalSid);
      WriteSid(ping, 12, AudioRemoteSid);
      byte nonce = RandomNumberGenerator.GetBytes(1)[0];
      ushort innerSequence = AudioPingInnerSeq++;
      ping[17] = nonce;
      ping[18] = (byte)innerSequence;
      ping[19] = (byte)(innerSequence >> 8);
      ping[20] = 0x06;
      AudioHeartbeat.RecordSent(innerSequence, nonce);
      await SendAudioRawAsync(audio, ping, token);
    }

    private void ParseCapabilities(byte[] packet)
    {
      int count = (
        packet.Length - CapabilitiesHeaderSize) /
        RadioCapabilitySize;

      if (count <= 0)
        throw new InvalidDataException(
          "Icom radio returned an empty capabilities packet.");

      int selected = -1;
      for (int i = 0; i < count; i++)
      {
        int offset =
          CapabilitiesHeaderSize + i * RadioCapabilitySize;
        byte civ = packet[offset + 0x52];

        if (civ > 0 && civ < 0xE0)
        {
          selected = offset;
          break;
        }
      }

      if (selected < 0)
        throw new InvalidDataException(
          "Icom LAN capabilities did not contain a usable CI-V radio.");

      packet.AsSpan(selected, 16)
        .CopyTo(RadioGuid);
      packet.AsSpan(selected + 0x0A, 6)
        .CopyTo(RadioMacAddress);

      RadioCommonCapability =
        BinaryPrimitives.ReadUInt16BigEndian(
          packet.AsSpan(selected + 0x07, 2));

      string name = ReadAsciiZ(
        packet.AsSpan(selected + 0x10, 32));
      if (!string.IsNullOrWhiteSpace(name))
        RadioName = name;

      RadioAudioName = ReadAsciiZ(
        packet.AsSpan(selected + 0x30, 32));
      RadioCivAddress = packet[selected + 0x52];
      RadioRxSampleCapabilities =
        BinaryPrimitives.ReadUInt16BigEndian(
          packet.AsSpan(selected + 0x53, 2));
      RadioTxSampleCapabilities =
        BinaryPrimitives.ReadUInt16BigEndian(
          packet.AsSpan(selected + 0x55, 2));
      RadioBaudRate =
        BinaryPrimitives.ReadUInt32BigEndian(
          packet.AsSpan(selected + 0x5A, 4));

      string identity =
        RadioCommonCapability == MacIdentityCapability
          ? $"MAC {BitConverter.ToString(RadioMacAddress)}"
          : "GUID";

      Publish(
        $"Direct Icom LAN capabilities: audio '{RadioAudioName}', " +
        $"identity {identity}, RX 0x{RadioRxSampleCapabilities:X4}, " +
        $"TX 0x{RadioTxSampleCapabilities:X4}.");
    }

    internal static bool MatchesControlEnvelope(
      ReadOnlySpan<byte> packet,
      uint localSid,
      uint remoteSid)
    {
      if (packet.Length < 16)
        return false;

      return
        BinaryPrimitives.ReadUInt32BigEndian(
          packet.Slice(0x08, 4)) == remoteSid &&
        BinaryPrimitives.ReadUInt32BigEndian(
          packet.Slice(0x0C, 4)) == localSid;
    }

    internal static bool IsMatchingLoginReply(
      ReadOnlySpan<byte> packet,
      uint localSid,
      uint remoteSid,
      ushort innerSequence,
      ushort tokenRequest)
    {
      return
        packet.Length == LoginResponseSize &&
        BinaryPrimitives.ReadUInt32LittleEndian(
          packet.Slice(0, 4)) == LoginResponseSize &&
        BinaryPrimitives.ReadUInt16LittleEndian(
          packet.Slice(4, 2)) == 0 &&
        MatchesControlEnvelope(packet, localSid, remoteSid) &&
        packet[0x15] == 0x00 &&
        BinaryPrimitives.ReadUInt16BigEndian(
          packet.Slice(0x16, 2)) == innerSequence &&
        BinaryPrimitives.ReadUInt16LittleEndian(
          packet.Slice(0x1A, 2)) == tokenRequest;
    }

    internal static bool IsMatchingAuthReply(
      ReadOnlySpan<byte> packet,
      uint localSid,
      uint remoteSid,
      byte requestType,
      ushort innerSequence,
      ReadOnlySpan<byte> requestAuthId)
    {
      if (requestAuthId.Length != 6)
        return false;

      return
        packet.Length == AuthSize &&
        BinaryPrimitives.ReadUInt32LittleEndian(
          packet.Slice(0, 4)) == AuthSize &&
        BinaryPrimitives.ReadUInt16LittleEndian(
          packet.Slice(4, 2)) == 0 &&
        MatchesControlEnvelope(packet, localSid, remoteSid) &&
        packet[0x14] == 0x02 &&
        packet[0x15] == requestType &&
        BinaryPrimitives.ReadUInt16BigEndian(
          packet.Slice(0x16, 2)) == innerSequence &&
        packet.Slice(0x1A, 2).SequenceEqual(
          requestAuthId.Slice(0, 2));
    }

    internal static bool IsMatchingCapabilitiesResponse(
      ReadOnlySpan<byte> packet,
      uint localSid,
      uint remoteSid,
      ushort innerSequence,
      ReadOnlySpan<byte> requestAuthId)
    {
      if (requestAuthId.Length != 6 ||
          packet.Length < CapabilitiesHeaderSize + RadioCapabilitySize ||
          (packet.Length - CapabilitiesHeaderSize) % RadioCapabilitySize != 0)
        return false;

      return
        BinaryPrimitives.ReadUInt32LittleEndian(
          packet.Slice(0, 4)) == packet.Length &&
        BinaryPrimitives.ReadUInt16LittleEndian(
          packet.Slice(4, 2)) == 0 &&
        MatchesControlEnvelope(packet, localSid, remoteSid) &&
        packet[0x14] == 0x02 &&
        packet[0x15] == 0x02 &&
        BinaryPrimitives.ReadUInt16BigEndian(
          packet.Slice(0x16, 2)) == innerSequence &&
        packet.Slice(0x1A, 6).SequenceEqual(requestAuthId);
    }

    internal static bool IsMatchingStreamStatus(
      ReadOnlySpan<byte> packet,
      uint localSid,
      uint remoteSid,
      ushort innerSequence,
      ReadOnlySpan<byte> requestAuthId) =>
      IsMatchingStreamResponse(
        packet,
        StatusSize,
        localSid,
        remoteSid,
        innerSequence,
        requestAuthId);

    internal static bool IsMatchingStreamGrant(
      ReadOnlySpan<byte> packet,
      uint localSid,
      uint remoteSid,
      ushort innerSequence,
      ReadOnlySpan<byte> requestAuthId) =>
      IsMatchingStreamResponse(
        packet,
        ConnInfoSize,
        localSid,
        remoteSid,
        innerSequence,
        requestAuthId);

    private static bool IsMatchingStreamResponse(
      ReadOnlySpan<byte> packet,
      int expectedLength,
      uint localSid,
      uint remoteSid,
      ushort innerSequence,
      ReadOnlySpan<byte> requestAuthId)
    {
      if (requestAuthId.Length != 6 ||
          packet.Length != expectedLength)
        return false;

      return
        BinaryPrimitives.ReadUInt32LittleEndian(
          packet.Slice(0, 4)) == expectedLength &&
        BinaryPrimitives.ReadUInt16LittleEndian(
          packet.Slice(4, 2)) == 0 &&
        MatchesControlEnvelope(packet, localSid, remoteSid) &&
        packet[0x14] == 0x02 &&
        packet[0x15] == 0x03 &&
        BinaryPrimitives.ReadUInt16BigEndian(
          packet.Slice(0x16, 2)) == innerSequence &&
        packet.Slice(0x1A, 6).SequenceEqual(requestAuthId);
    }

    private static UdpClient CreateBoundClient(
      IPAddress localAddress)
    {
      var client = new UdpClient(
        AddressFamily.InterNetwork);

      client.Client.SetSocketOption(
        SocketOptionLevel.Socket,
        SocketOptionName.ReuseAddress,
        false);

      client.Client.Bind(
        new IPEndPoint(localAddress, 0));

      return client;
    }

    private static IPAddress ResolveLocalAddress(
      IPAddress remoteAddress,
      int remotePort)
    {
      using var socket = new Socket(
        AddressFamily.InterNetwork,
        SocketType.Dgram,
        ProtocolType.Udp);

      socket.Connect(
        new IPEndPoint(
          remoteAddress,
          remotePort));

      return ((IPEndPoint)socket.LocalEndPoint!)
        .Address;
    }

    private static uint BuildSessionId(
      IPAddress localAddress,
      int localPort)
    {
      byte[] bytes = localAddress.GetAddressBytes();

      return
        ((uint)bytes[2] << 24) |
        ((uint)bytes[3] << 16) |
        (uint)(localPort & 0xFFFF);
    }

    private static void WriteSid(
      byte[] packet,
      int offset,
      uint sid) =>
      BinaryPrimitives.WriteUInt32BigEndian(
        packet.AsSpan(offset, 4),
        sid);

    private static string NormalizeClientName(
      string value)
    {
      string text = string.IsNullOrWhiteSpace(value)
        ? "icom-pc"
        : value.Trim();

      byte[] bytes = Encoding.ASCII.GetBytes(text);
      if (bytes.Length <= 15)
        return text;

      return Encoding.ASCII.GetString(
        bytes,
        0,
        15);
    }

    private static void WriteAsciiZ(
      Span<byte> destination,
      string value)
    {
      destination.Clear();
      byte[] bytes = Encoding.ASCII.GetBytes(value);
      bytes.AsSpan(
          0,
          Math.Min(bytes.Length, destination.Length - 1))
        .CopyTo(destination);
    }

    private static string ReadAsciiZ(
      ReadOnlySpan<byte> bytes)
    {
      int zero = bytes.IndexOf((byte)0);
      ReadOnlySpan<byte> text =
        zero >= 0
          ? bytes[..zero]
          : bytes;

      return Encoding.ASCII.GetString(text);
    }

    internal static byte[] EncodePasscode(
      string value)
    {
      // Icom LAN credential substitution table. Index 32 corresponds to ASCII
      // space; entries through index 126 cover printable ASCII.
      byte[] table =
      {
        0x47, 0x5D, 0x4C, 0x42, 0x66, 0x20, 0x23, 0x46,
        0x4E, 0x57, 0x45, 0x3D, 0x67, 0x76, 0x60, 0x41,
        0x62, 0x39, 0x59, 0x2D, 0x68, 0x7E, 0x7C, 0x65,
        0x7D, 0x49, 0x29, 0x72, 0x73, 0x78, 0x21, 0x6E,
        0x5A, 0x5E, 0x4A, 0x3E, 0x71, 0x2C, 0x2A, 0x54,
        0x3C, 0x3A, 0x63, 0x4F, 0x43, 0x75, 0x27, 0x79,
        0x5B, 0x35, 0x70, 0x48, 0x6B, 0x56, 0x6F, 0x34,
        0x32, 0x6C, 0x30, 0x61, 0x6D, 0x7B, 0x2F, 0x4B,
        0x64, 0x38, 0x2B, 0x2E, 0x50, 0x40, 0x3F, 0x55,
        0x33, 0x37, 0x25, 0x77, 0x24, 0x26, 0x74, 0x6A,
        0x28, 0x53, 0x4D, 0x69, 0x22, 0x5C, 0x44, 0x31,
        0x36, 0x58, 0x3B, 0x7A, 0x51, 0x5F, 0x52
      };

      byte[] result = new byte[16];
      byte[] input = Encoding.ASCII.GetBytes(value ?? string.Empty);

      for (int i = 0;
           i < input.Length && i < result.Length;
           i++)
      {
        int p = input[i] + i;

        if (p > 126)
          p = 32 + p % 127;

        if (p >= 32 && p <= 126)
          result[i] = table[p - 32];
      }

      return result;
    }

    private void Publish(string message) =>
      StatusChanged?.Invoke(message);

    private void ThrowIfDisposed()
    {
      if (Disposed)
        throw new ObjectDisposedException(
          nameof(IcomLanDirectSession));
    }

    public void Dispose()
    {
      if (Disposed) return;
      Disposed = true;
      Volatile.Read(ref digitalWaveform)?.Fail(new IOException("Native Icom TX session disposed."));

      try { Control?.Close(); }
      catch (Exception ex) { Log.Debug("Icom Direct LAN control socket disposal failed ({Type})", ex.GetType().Name); }
      try { Civ?.Close(); }
      catch (Exception ex) { Log.Debug("Icom Direct LAN CI-V socket disposal failed ({Type})", ex.GetType().Name); }
      try { AudioSink?.Close(); }
      catch (Exception ex) { Log.Debug("Icom Direct LAN audio socket disposal failed ({Type})", ex.GetType().Name); }

      Control = null;
      Civ = null;
      AudioSink = null;

      TxAudio.Writer.TryComplete();
      ControlSendLock.Dispose();
      CivSendLock.Dispose();
      AudioSendLock.Dispose();
    }
  }
}
