using System.Diagnostics;
using SkyRoof.Remote.Foundation.Signals;

namespace SkyRoof.Remote.Dsp;

/// <summary>Display-only tap before IQ conjugation/mixing. No source reads, bounded FFT rate.
/// Sample coordinates are original recording positions; MAX may skip display rows, never decoder samples.</summary>
internal sealed class ReplaySpectrumTap(int rate, Action<ReplaySpectrumRow> publish)
{
    private const int FftSize = 1024;
    private readonly float[] _window = new float[FftSize * 2];
    private int _filled;
    private long _lastSample = long.MinValue, _nextTick;
    private long _expected = -1;

    internal void Push(ReadOnlySpan<float> iq, long first)
    {
        if (_expected != first) _filled = 0;
        int count = iq.Length / 2;
        _expected = first + count;
        if (count >= FftSize)
        {
            iq[^_window.Length..].CopyTo(_window);
            _filled = FftSize;
        }
        else
        {
            int keep = Math.Min(_filled, FftSize - count);
            _window.AsSpan((_filled - keep) * 2, keep * 2).CopyTo(_window);
            iq.CopyTo(_window.AsSpan(keep * 2));
            _filled = keep + count;
        }
        if (_filled < FftSize) return;
        long now = Stopwatch.GetTimestamp();
        long period = Stopwatch.Frequency / 30;
        if (_lastSample != long.MinValue &&
            (_expected - _lastSample < Math.Max(1, rate / 60) || now < _nextTick)) return;
        _lastSample = _expected;
        _nextTick = _nextTick > 0 && now - _nextTick < period ? _nextTick + period : now + period;
        publish(new(_expected - FftSize, _expected, ReplaySpectrum.Instantaneous(_window)));
    }
}
