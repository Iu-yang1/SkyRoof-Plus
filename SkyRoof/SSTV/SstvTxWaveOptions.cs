using System;

namespace SkyRoof.SSTV;

public readonly record struct SstvTxWaveOptions(double ClockPpm, double? Level = null)
{
    internal double ClockScale => 1 + ClockPpm / 1e6;
    internal double Amplitude => Level ?? 1;

    internal void Validate()
    {
        if (!double.IsFinite(ClockPpm) || Math.Abs(ClockPpm) > 1000)
            throw new ArgumentOutOfRangeException(nameof(ClockPpm));
        if (!double.IsFinite(Amplitude) || Amplitude < 0 || Amplitude > 1)
            throw new ArgumentOutOfRangeException(nameof(Level));
    }
}
