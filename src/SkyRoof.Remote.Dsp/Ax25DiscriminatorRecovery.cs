using VE3NEA.SkyTlm.Core;
using VE3NEA.SkyTlm.Deframing;

namespace SkyRoof.Remote.Dsp;

/// <summary>Decode already FM-discriminated audio without synthesizing a second RF carrier.
/// Nominal-clock phase bank, hard FCS only, bounded overlapping sample windows.
/// Intended as a complementary path for short FSK AX.25 recordings.</summary>
internal sealed class Ax25DiscriminatorRecovery
{
    private readonly SignalParams _signal;
    private readonly Action<Frame> _accept;
    private readonly Ax25G3ruhDeframer _deframer = new(new Ax25Options { ChaseFlipBits = 0 });
    private readonly float[] _buffer;
    private readonly int _overlap;
    private readonly double _period;
    private readonly List<Frame> _recent = [];
    private int _count;
    private long _origin;

    internal Ax25DiscriminatorRecovery(SignalParams signal, Action<Frame> accept)
    {
        _signal = signal;
        _accept = accept;
        _period = signal.SampleRate / signal.Baud;
        _overlap = checked((int)Math.Ceiling((_deframer.MaxFrameBits + 64) * _period));
        _buffer = new float[checked(_overlap + (int)signal.SampleRate)];
    }

    internal void Push(ReadOnlySpan<float> samples)
    {
        while (!samples.IsEmpty)
        {
            int take = Math.Min(samples.Length, _buffer.Length - _count);
            samples[..take].CopyTo(_buffer.AsSpan(_count));
            _count += take;
            samples = samples[take..];
            if (_count != _buffer.Length) continue;
            Decode();
            int advance = _count - _overlap;
            _buffer.AsSpan(advance, _overlap).CopyTo(_buffer);
            _origin += advance;
            _count = _overlap;
            _recent.RemoveAll(frame => frame.TimeSeconds < (_origin - 2 * _period) / _signal.SampleRate);
        }
    }

    internal void Flush()
    {
        if (_count > 0) Decode();
        _count = 0;
        _recent.Clear();
    }

    private void Decode()
    {
        int phases = Math.Max(1, (int)Math.Ceiling(_period));
        var recovered = new List<Frame>();
        foreach (int phase in Enumerable.Range(0, phases))
            SearchPhase(phase, recovered);
        foreach (var frame in recovered.OrderBy(frame => frame.TimeSeconds))
        {
            _recent.Add(frame);
            _accept(frame);
        }
    }

    private void SearchPhase(int phase, List<Frame> recovered)
    {
        int width = Math.Max(1, (int)Math.Round(_period * .3));
        double first = phase * _period / Math.Ceiling(_period) + width;
        if (first + width >= _count) return;
        int count = (int)Math.Ceiling((_count - width - first) / _period);
        var soft = new float[count];
        foreach (int i in Enumerable.Range(0, count))
        {
            int left = (int)Math.Round(first + i * _period - width / 2.0);
            float sum = 0;
            foreach (float sample in _buffer.AsSpan(left, width)) sum += sample;
            soft[i] = sum / width;
        }
        var symbols = new SoftSymbols { Soft = soft, SymbolRate = _signal.Baud, SamplesPerSymbol = _period };
        foreach (var frame in _deframer.Deframe(symbols, _signal))
        {
            if (frame.CrcValid != true || frame.SoftBitOffset < 0) continue;
            double time = (_origin + first + (frame.SoftBitOffset + 1) * _period) / _signal.SampleRate;
            if (_recent.Concat(recovered).Any(old => Math.Abs(old.TimeSeconds - time) <= 2 / _signal.Baud &&
                old.Bytes.AsSpan().SequenceEqual(frame.Bytes))) continue;
            recovered.Add(frame with { TimeSeconds = time, Note = "Direct FM discriminator / nominal clock / hard FCS" });
        }
    }
}
