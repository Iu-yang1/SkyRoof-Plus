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
    private long _lastSample = long.MinValue, _lastTick;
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
        if (_lastSample != long.MinValue &&
            (_expected - _lastSample < Math.Max(1, rate / 20) || now - _lastTick < Stopwatch.Frequency / 20)) return;
        _lastSample = _expected;
        _lastTick = now;
        publish(new(_expected - FftSize, _expected, ReplaySpectrum.Instantaneous(_window)));
    }
}
