namespace SkyRoof.Remote.Foundation.Signals;

/// <summary>Offline, centered 129-tap Hilbert reconstruction of the existing
/// 48 kHz / 12 kHz real IF format. The coefficients match the live converter;
/// file lookahead removes its 64-sample group delay from recording coordinates.</summary>
internal static class ReplayRealIf
{
    internal const int Half = 64;
    private static readonly double[] Taps = Build();

    private static double[] Build()
    {
        var taps = new double[2 * Half + 1];
        for (int k = 1; k < taps.Length; k += 2)
        {
            int lag = k - Half;
            double window = 0.54 - 0.46 * Math.Cos(2 * Math.PI * k / (taps.Length - 1));
            taps[k] = 2 * window / (Math.PI * lag);
        }
        return taps;
    }

    internal static void Convert(ReadOnlySpan<float> padded, Span<float> iq, long first)
    {
        for (int n = 0; n < iq.Length / 2; n++)
        {
            float real = padded[n + Half];
            double imag = 0;
            for (int k = 1; k < Taps.Length; k += 2)
                imag += Taps[k] * padded[n + 2 * Half - k];
            // 12 kHz is exactly Fs/4. Absolute sample index makes arbitrary seeks phase-consistent.
            var pair = ((first + n) & 3) switch
            {
                0 => (real, (float)imag),
                1 => ((float)imag, -real),
                2 => (-real, -(float)imag),
                _ => (-(float)imag, real)
            };
            iq[2 * n] = pair.Item1; iq[2 * n + 1] = pair.Item2;
        }
    }
}
