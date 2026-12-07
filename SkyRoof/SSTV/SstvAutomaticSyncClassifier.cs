using System;
using System.Collections.Generic;
using System.Linq;

namespace SkyRoof.SSTV;

internal readonly record struct SstvSyncModeMatch(SstvTxModeProfile Mode, long StartSample);
internal readonly record struct SstvSyncPulse(long Start, int Length, int SyncHz = 1200);

internal sealed class SstvAutomaticSyncClassifier
{
    private static readonly (SstvTxModeProfile Mode, SstvRasterTiming Timing)[] modes =
        SstvTxModeProfile.All.Select(m => (m, SstvRasterTiming.For(m)))
            .Where(m => m.Item2.SyncMs >= 4).ToArray();
    private readonly Queue<SstvSyncPulse> widePulses = new();
    private readonly Queue<SstvSyncPulse> narrowPulses = new();
    private SstvAfToneDiscriminator discriminator = new();
    private readonly double[] average = new double[24];
    private int index, count, run, runHz;
    private double sum;
    private long runStart;

    public SstvSyncModeMatch? Push(ReadOnlySpan<float> audio, long first)
    {
        foreach (float sample in audio)
        {
            double tone = discriminator.Process(sample);
            int syncHz = 0;
            if (discriminator.HasTone)
            {
                sum += tone - average[index];
                average[index] = tone;
                if (++index == average.Length) index = 0;
                count = Math.Min(count + 1, average.Length);
                double hz = sum / count;
                if (Math.Abs(hz - 1200) <= 80) syncHz = 1200;
                else if (Math.Abs(hz - 1900) <= 60) syncHz = 1900;
            }
            else if (count != 0)
            {
                Array.Clear(average);
                index = count = 0;
                sum = 0;
            }
            long now = first++;
            if (syncHz == runHz && run > 0)
            {
                run++;
                continue;
            }
            if (run > 0)
            {
                var pulse = new SstvSyncPulse(runStart, run, runHz);
                run = 0;
                if (Observe(pulse) is { } match) return match;
            }
            if (syncHz != 0)
            {
                runHz = syncHz;
                runStart = now;
                run = 1;
            }
        }
        return null;
    }

    internal SstvSyncModeMatch? Observe(SstvSyncPulse pulse)
    {
        if (pulse.Length < 120 || pulse.Length > 1800) return null;
        if (pulse.SyncHz is not (1200 or 1900)) return null;
        var pulses = pulse.SyncHz == 1900 ? narrowPulses : widePulses;
        pulses.Enqueue(pulse);
        while (pulses.Count > 4) pulses.Dequeue();
        if (pulses.Count < 4) return null;
        var recent = pulses.ToArray();
        var matches = modes.Where(m => m.Timing.SyncHz == pulse.SyncHz &&
            Matches(recent, m.Timing)).ToArray();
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
        widePulses.Clear();
        narrowPulses.Clear();
        discriminator = new();
        Array.Clear(average);
        index = count = run = runHz = 0;
        sum = 0;
    }
}
