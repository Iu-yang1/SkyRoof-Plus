using System.Numerics;

namespace SkyRoof.Remote.Foundation.Signals;

internal static class ReplayFir
{
    internal static float Dot(ReadOnlySpan<float> samples, ReadOnlySpan<float> taps)
    {
        int i = 0, width = Vector<float>.Count;
        Vector<float> sum = Vector<float>.Zero;
        for (; i <= taps.Length - width; i += width)
            sum += new Vector<float>(samples.Slice(i, width)) * new Vector<float>(taps.Slice(i, width));
        float result = Vector.Sum(sum);
        for (; i < taps.Length; i++) result += samples[i] * taps[i];
        return result;
    }
}

/// <summary>Replay-only multistage channelizer. Translate before decimation;
/// each 2:1 halfband stage rejects folding images before the rational FIR.
/// The cumulative FIR delay is exposed in source-time coordinates.</summary>
public sealed class ReplayChannelizer
{
    private readonly ReplayHalfband[] _stages;
    private readonly IqChannelizer _final;
    private readonly double _stepRe, _stepIm;
    private double _oscRe = 1, _oscIm;
    private long _mixed;

    public int StageCount => _stages.Length;
    public double GroupDelaySeconds { get; }

    public ReplayChannelizer(int rate, double offsetHz, double bandwidthHz)
    {
        if (rate <= 0 || !double.IsFinite(offsetHz) || !double.IsFinite(bandwidthHz) ||
            bandwidthHz <= 0 || Math.Abs(offsetHz) + bandwidthHz / 2 >= rate / 2.0)
            throw new ArgumentException("Selected channel exceeds recorded Nyquist range.");
        var stages = new List<ReplayHalfband>();
        int intermediate = rate;
        double delay = 0;
        while (intermediate >= 192000 && (intermediate & 1) == 0)
        {
            var stage = new ReplayHalfband();
            stages.Add(stage);
            delay += stage.Delay / (double)intermediate;
            intermediate /= 2;
        }
        _stages = stages.ToArray();
        (_stepIm, _stepRe) = Math.SinCos(-2 * Math.PI * offsetHz / rate);
        _final = new IqChannelizer(intermediate, _stages.Length == 0 ? offsetHz : 0, bandwidthHz, vectorized: true);
        GroupDelaySeconds = delay + _final.GroupDelaySeconds;
    }

    public float[] Process(ReadOnlySpan<float> input)
    {
        if (_stages.Length == 0) return _final.Process(input);
        if ((input.Length & 1) != 0) throw new ArgumentException("Expected IQ pairs.");
        var data = input.ToArray();
        for (int n = 0; n < data.Length; n += 2)
        {
            float i = data[n], q = data[n + 1];
            data[n] = (float)(i * _oscRe - q * _oscIm);
            data[n + 1] = (float)(i * _oscIm + q * _oscRe);
            (_oscRe, _oscIm) = (_oscRe * _stepRe - _oscIm * _stepIm,
                _oscRe * _stepIm + _oscIm * _stepRe);
            if ((++_mixed & 4095) == 0)
            {
                double magnitude = Math.Sqrt(_oscRe * _oscRe + _oscIm * _oscIm);
                _oscRe /= magnitude;
                _oscIm /= magnitude;
            }
        }
        foreach (var stage in _stages) data = stage.Process(data);
        return _final.Process(data);
    }
}

internal sealed class ReplayHalfband
{
    private const int Length = 63;
    private static readonly float[] Taps = CreateTaps();
    private readonly float[] _real = new float[2 * Length], _imag = new float[2 * Length];
    private int _head;
    private bool _odd;
    internal int Delay => Length / 2;

    internal float[] Process(ReadOnlySpan<float> input)
    {
        var output = new float[((input.Length / 2 + 1) / 2) * 2];
        int written = 0;
        for (int n = 0; n < input.Length; n += 2)
        {
            _head = (_head + 1) % Length;
            _real[_head] = _real[_head + Length] = input[n];
            _imag[_head] = _imag[_head + Length] = input[n + 1];
            if (!_odd)
            {
                output[written++] = ReplayFir.Dot(_real.AsSpan(_head + 1, Length), Taps);
                output[written++] = ReplayFir.Dot(_imag.AsSpan(_head + 1, Length), Taps);
            }
            _odd = !_odd;
        }
        Array.Resize(ref output, written);
        return output;
    }

    private static float[] CreateTaps()
    {
        var taps = new float[Length];
        double sum = 0;
        for (int i = 0; i < Length; i++)
        {
            int t = i - Length / 2;
            double sinc = t == 0 ? .5 : (t & 1) == 0 ? 0 : Math.Sin(Math.PI * t / 2) / (Math.PI * t);
            double w = 2 * Math.PI * i / (Length - 1);
            taps[i] = (float)(sinc * (.42 - .5 * Math.Cos(w) + .08 * Math.Cos(2 * w)));
            sum += taps[i];
        }
        for (int i = 0; i < Length; i++) taps[i] = (float)(taps[i] / sum);
        return taps;
    }
}
