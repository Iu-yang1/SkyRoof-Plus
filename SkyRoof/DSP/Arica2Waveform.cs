using System.Numerics;

namespace SkyRoof.Telemetry;

public sealed record Arica2WaveformOptions(int SampleRate = 48000, double Bt = 0.5,
    double DeviationHz = 1200, float Amplitude = 0.5f, bool Invert = false);

/// <summary>Configurable continuous phase Gaussian-shaped FSK. The default modulation
/// index is 0.5; BT and radio input scaling must be verified with an independent modem.
/// The baseband output is intended for flat FM data inputs, not an audio FSK carrier.</summary>
public static class Arica2Waveform
{
    public static float[] CreateBaseband(ReadOnlySpan<byte> symbols, Arica2WaveformOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.SampleRate < Arica2G3ruh.SymbolRate ||
            options.SampleRate % Arica2G3ruh.SymbolRate != 0)
            throw new ArgumentOutOfRangeException(nameof(options), "Sample rate must be an integer multiple of symbol rate.");
        if (!double.IsFinite(options.Bt) || options.Bt <= 0 ||
            !double.IsFinite(options.DeviationHz) || options.DeviationHz <= 0 ||
            options.DeviationHz >= options.SampleRate / 2d ||
            !float.IsFinite(options.Amplitude) || options.Amplitude is <= 0 or > 1)
            throw new ArgumentOutOfRangeException(nameof(options));

        int sps = options.SampleRate / Arica2G3ruh.SymbolRate;
        if (symbols.IsEmpty) return Array.Empty<float>();
        foreach (byte symbol in symbols)
            if (symbol > 1) throw new ArgumentException("Symbols must be binary.", nameof(symbols));

        // Gaussian low-pass impulse response, B is the one-sided -3 dB bandwidth.
        double sigma = Math.Sqrt(Math.Log(2)) / (2 * Math.PI * options.Bt);
        int radius = checked((int)Math.Ceiling(4 * sigma * sps));
        var kernel = new double[checked(2 * radius + 1)];
        double sum = 0;
        for (int n = -radius; n <= radius; n++)
        {
            double t = n / (double)sps;
            double weight = Math.Exp(-0.5 * t * t / (sigma * sigma));
            kernel[n + radius] = weight;
            sum += weight;
        }
        for (int k = -radius; k <= radius; k++) kernel[k + radius] /= sum;

        var samples = new float[checked(symbols.Length * sps)];
        int polarity = options.Invert ? -1 : 1;
        for (int n = 0; n < samples.Length; n++)
        {
            double value = 0;
            for (int k = -radius; k <= radius; k++)
            {
                int source = Math.Clamp(n - k, 0, samples.Length - 1) / sps;
                value += kernel[k + radius] * (symbols[source] == 0 ? -1 : 1);
            }
            samples[n] = (float)(value * polarity * options.Amplitude);
        }
        return samples;
    }

    public static Complex[] CreateIq(ReadOnlySpan<byte> symbols, Arica2WaveformOptions options)
    {
        var baseband = CreateBaseband(symbols, options);
        var iq = new Complex[baseband.Length];
        double phase = 0;
        double phaseScale = 2 * Math.PI * options.DeviationHz /
            (options.SampleRate * options.Amplitude);
        int n = 0;
        foreach (float sample in baseband)
        {
            phase = Math.IEEERemainder(phase + phaseScale * sample, 2 * Math.PI);
            iq[n++] = Complex.FromPolarCoordinates(options.Amplitude, phase);
        }
        return iq;
    }
}
