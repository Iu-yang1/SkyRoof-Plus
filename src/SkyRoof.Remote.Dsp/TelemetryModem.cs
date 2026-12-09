using MathNet.Numerics;
using SkyRoof.Remote.Ipc;
using VE3NEA.SkyTlm.Core;

namespace SkyRoof.Remote.Dsp;

internal sealed class TelemetryModem : IDisposable
{
    private readonly StreamingPipeline? _pipeline;
    private readonly TelemetryMediaAssembler? _media;
    private readonly TelemetrySstvAssembler? _sstv;
    private delegate Complex32[] ConvertPcm(ReadOnlySpan<float> pcm);
    private readonly ConvertPcm? _convert;
    private readonly Action<Frame, bool> _frame;
    private readonly AsrtuTmShortKissTransport? _asrtu;
    private readonly bool _unne;

    public TelemetryModem(TelemetryRxConfiguration config, Action<Frame, bool> frame,
        Action<TelemetryMediaProduct>? product = null, Action<object>? sstvStatus = null, bool offlineReplay = false,
        Action<double, float[]>? softBurst = null)
    {
        _frame = frame;
        if (config.DecodeSstv || config.SstvOnly)
        {
            if (config.Input is not ("fm-discriminator" or "iq-cf32" or "tone-audio"))
                throw new ArgumentException("SSTV requires FM discriminator audio or CF32 IQ.");
            if (product is not null) _sstv = new TelemetrySstvAssembler(product, config, sstvStatus, offlineReplay);
        }
        if (config.SstvOnly) return;
        var signal = CreateSignal(config);
        _unne = IsUnne(config) && signal.Framing == Framing.HADES;
        if (config.DecodeMedia && product is not null)
            _media = new TelemetryMediaAssembler(signal, config.NoradId, product, _unne, offlineReplay);
        if (config.NoradId == 61781 && signal.Framing == Framing.CCSDS && config.DownlinkHz == 435400000)
            _asrtu = new AsrtuTmShortKissTransport();
        if (config.Input == "iq-cf32") _convert = null;
        else if (config.Input == "fm-discriminator" || signal.Modulation == Modulation.AFSK && config.Input == "tone-audio")
            {
            var fm = new TelemetryAfskFmIqConverter(signal.Modulation == Modulation.AFSK ? 1800 : signal.Deviation ?? signal.Baud / 4);
            _convert = samples => fm.Convert(samples);
        }
        else
            {
            var tone = new TelemetryRealAudioIqConverter(config.Input == "real-if" ? 12000 : config.CenterHz);
            _convert = samples => tone.Convert(samples);
        }
        bool nativeUnne = false;
        _pipeline = _unne ? new StreamingPipeline(signal, BuildUnneOptions(signal, out nativeUnne)) : new StreamingPipeline(signal);
        if (_unne)
            _pipeline.BurstDecoded += report =>
            {
                softBurst?.Invoke(report.TimeSeconds, report.Soft.Soft);
                foreach (var packet in nativeUnne ? report.Frames : Unne1bDeframer.Decode(report.Soft))
                {
                    // Native frames already have per-frame coordinates from the pipeline.
                    // The fallback has only the burst coordinate.
                    var decoded = nativeUnne ? packet : packet with
                    {
                        BurstIndex = report.Index, TimeSeconds = report.TimeSeconds,
                        CfoHz = report.Burst.CfoHz, SnrDb = report.Burst.SnrDb
                    };
                    _frame(decoded, false);
                    _media?.Push(decoded);
                }
            };
        else _pipeline.FrameDecoded += OnFrame;
    }

    internal static SignalParams CreateSignal(TelemetryRxConfiguration c)
    {
        if (!Enum.TryParse<Modulation>(c.Modulation, true, out var modulation) ||
            modulation is not (Modulation.BPSK or Modulation.QPSK or Modulation.AFSK or Modulation.FSK or Modulation.GMSK or Modulation.GFSK) ||
            !Enum.TryParse<Framing>(c.Framing, true, out var framing) || !Enum.IsDefined(framing) || framing == Framing.Unknown ||
            !double.IsFinite(c.Baud) || c.Baud <= 0 || c.Baud >= 24000 ||
            !double.IsFinite(c.DeviationHz) || c.DeviationHz < 0 ||
            c.Input is not ("tone-audio" or "fm-discriminator" or "real-if" or "iq-cf32") ||
            (c.Input != "iq-cf32" && c.CenterHz is <= 0 or >= 24000))
            throw new ArgumentException("Invalid telemetry modem profile.");
        return new SignalParams(c.Baud, modulation, framing, 48000, c.DeviationHz > 0 ? c.DeviationHz : null)
        {
            Differential = c.DifferentialMode switch
            {
                "differential" => true, "coherent" => false, "auto" => null,
                _ => c.Differential || framing == Framing.AO40FEC ? true : null
            },
            Manchester = c.Manchester ? true : null,
            AfCarrier = c.AfCarrierHz > 0 ? c.AfCarrierHz : null,
            Convolutional = c.Convolutional.Length > 0 ? c.Convolutional : null,
            FrameSize = c.FrameSize > 0 ? c.FrameSize : null,
            RsInterleaving = c.RsInterleaving > 0 ? c.RsInterleaving : null,
            RsBasis = c.RsBasis.Length > 0 ? c.RsBasis : null,
            RsEnabled = OptionalSwitch(c.RsMode), Scrambler = OptionalSwitch(c.ScramblerMode)
        };
    }

    internal static bool IsUnne(TelemetryRxConfiguration config) =>
        config.DecoderProtocol == "unne1b" || config.NoradId == Unne1bDeframer.NoradId;

    private static bool? OptionalSwitch(string mode) => mode switch
    {
        "on" => true, "off" => false, "" or "auto" => null,
        _ => throw new ArgumentException("Invalid CCSDS option.")
    };

    internal void UpdateSstv(TelemetryRxConfiguration config) => _sstv?.ApplySettings(config);

    public void Push(ReadOnlySpan<float> pcm, DateTime sampleEndUtc = default)
    {
        _sstv?.PushAudio(pcm, sampleEndUtc);
        if (_pipeline is null) return;
        Complex32[] iq = (_convert ?? throw new InvalidOperationException("PCM cannot feed complex IQ mode."))(pcm);
        _pipeline.Push(iq);
    }

    public void PushIq(ReadOnlySpan<Complex32> iq)
    {
        _pipeline?.Push(iq);
        _sstv?.PushIq(iq);
    }

    private static StreamingOptions BuildUnneOptions(SignalParams signal, out bool native)
    {
        var options = new StreamingOptions { GateByShape = signal.Deviation is > 0,
            DecodeRejected = signal.Deviation is null, HangoverMs = 250, GuardMs = 160, MaxBurstSeconds = 16 };
        var type = typeof(StreamingPipeline).Assembly.GetType("VE3NEA.SkyTlm.Deframing.Unne1bDeframer");
        var property = typeof(StreamingOptions).GetProperty("DeframerOverride");
        native = type is not null && property is not null;
        if (type is not null && property is not null)
        {
            property.SetValue(options, Activator.CreateInstance(type));
            typeof(StreamingOptions).GetProperty("RecoverFadedTail")?.SetValue(options, true);
        }
        return options;
    }

    private void OnFrame(Frame frame)
    {
        _frame(frame, false);
        _media?.Push(frame);
        if (_asrtu is not null)
            foreach (var inner in _asrtu.Push(frame)) _frame(inner, true);
    }

    public void Flush()
    {
        _pipeline?.Flush();
        _media?.Flush();
        _sstv?.Flush();
    }

    public void Dispose()
    {
        try { _pipeline?.Dispose(); }
        finally
        {
            try { _media?.Dispose(); }
            finally { _sstv?.Dispose(); }
        }
    }
}
