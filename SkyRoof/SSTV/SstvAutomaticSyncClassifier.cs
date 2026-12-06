using System;
using System.Collections.Generic;
using System.Linq;

namespace SkyRoof.SSTV;

internal readonly record struct SstvSyncModeMatch(SstvTxModeProfile Mode, long StartSample);
internal readonly record struct SstvSyncPulse(long Start, int Length);

internal sealed class SstvAutomaticSyncClassifier
{
    private static readonly (SstvTxModeProfile Mode, SstvRasterTiming Timing)[] modes =
        SstvTxModeProfile.All.Select(m => (m, SstvRasterTiming.For(m)))
            .Where(m => m.Item2.SyncMs >= 4 && m.Item2.SyncHz == 1200).ToArray();
    private readonly Queue<SstvSyncPulse> pulses = new();
    private SstvAfToneDiscriminator discriminator = new();
    private readonly double[] average = new double[24];
    private int index, count, run;
    private double sum;
    private long runStart;

    public SstvSyncModeMatch? Push(ReadOnlySpan<float> audio, long first)
    {
        foreach (float sample in audio)
        {
            double tone = discriminator.Process(sample);
            sum += tone - average[index];
            average[index] = tone;
            if (++index == average.Length) index = 0;
            count = Math.Min(count + 1, average.Length);
            bool sync = Math.Abs(sum / count - 1200) <= 80;
            long now = first++;
            if (sync)
            {
                if (run++ == 0) runStart = now;
                continue;
            }
            if (run == 0) continue;
            var pulse = new SstvSyncPulse(runStart, run);
            run = 0;
            if (Observe(pulse) is { } match) return match;
        }
        return null;
    }

    internal SstvSyncModeMatch? Observe(SstvSyncPulse pulse)
    {
        if (pulse.Length < 120 || pulse.Length > 1800) return null;
        pulses.Enqueue(pulse);
        while (pulses.Count > 4) pulses.Dequeue();
        if (pulses.Count < 4) return null;
        var recent = pulses.ToArray();
        var matches = modes.Where(m => Matches(recent, m.Timing)).ToArray();
        if (matches.Length != 1) return null;
        var match = matches[0];
        double edge = pulse.Start + (pulse.Length - match.Timing.SyncMs * 48) / 2 - 31;
        return new(match.Mode, Math.Max(0, (long)Math.Round(edge - match.Timing.SyncAtMs * 48)));
    }

    private static bool Matches(SstvSyncPulse[] recent, SstvRasterTiming timing)
    {
        double period = timing.LineMs * 48, length = timing.SyncMs * 48;
        for (int i = 0; i < recent.Length; i++)
        {
            if (recent[i].Length < .45 * length || recent[i].Length > 1.7 * length) return false;
            if (i > 0 && Math.Abs(recent[i].Start - recent[i - 1].Start - period) > Math.Max(96, period * .003))
                return false;
        }
        return true;
    }

    public void Reset()
    {
        pulses.Clear();
        discriminator = new();
        Array.Clear(average);
        index = count = run = 0;
        sum = 0;
    }
}
