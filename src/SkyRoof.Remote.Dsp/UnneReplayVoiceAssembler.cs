using VE3NEA.SkyTlm.Audio;
using VE3NEA.SkyTlm.Audio.Codec2;
using VE3NEA.SkyTlm.Core;

namespace SkyRoof.Remote.Dsp;

/// <summary>UNNE-1B's unprotected Type 15 subframes. Retain one numbered message,
/// including late/out-of-order fragments, and decode once on completion.</summary>
internal sealed class UnneReplayVoiceAssembler(Action<TelemetryMediaProduct> publish)
{
    private readonly SortedDictionary<int, byte[]> _payloads = new();
    private double _firstTime, _latestTime;
    private const double MessageGapSeconds = 12;

    internal void Push(Frame frame)
    {
        if (frame.Framing != Framing.HADES || frame.CrcValid is not null ||
            frame.Bytes.Length != 37 || frame.Bytes[0] != 0xFC) return;
        double time = frame.TimeSeconds;
        if (_payloads.Count != 0 && time - _latestTime > MessageGapSeconds) Flush();
        if (_payloads.Count == 0) _firstTime = _latestTime = time;
        else
        {
            _firstTime = Math.Min(_firstTime, time);
            _latestTime = Math.Max(_latestTime, time);
        }
        _payloads.TryAdd(frame.Bytes[1], frame.Bytes[2..]);
    }

    internal void Flush()
    {
        if (_payloads.Count == 0) return;
        int first = _payloads.Keys.First(), last = _payloads.Keys.Last();
        int count = _payloads.Count, span = last - first + 1;
        using var decoder = new Codec2Decoder(Codec2Variant.HadesSa700C);
        decoder.BerEstimate = 1f - (float)count / span;
        short[] pcm = decoder.Decode(_payloads, first, last);
        byte[] wav = WavWriter.Write(pcm, Codec2Decoder.SampleRate);
        _payloads.Clear();
        publish(new("wav", wav, "UNNE-1B CODEC2 700C (received span, no per-fragment CRC)",
            count, span, count == span, StartSeconds: _firstTime));
    }
}
