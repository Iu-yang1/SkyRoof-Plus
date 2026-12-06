using System;
using System.Threading;

namespace SkyRoof.SSTV;

internal sealed record SstvTimedFrequencyObservation(string Session, long SampleIndex, DateTime SampleUtc, double RawOffsetHz, int ManualHz);

public sealed partial class SstvAudioReceiveSession
{
    private void UpdateFrequencyObservation(SstvLiveRasterReceiver raster, DateTime endUtc, long samples,
        string session, int manualHz, int version)
    {
        if (Volatile.Read(ref epoch) != version) return;
        var current = Volatile.Read(ref latestFrequencyObservation);
        if (endUtc.Kind != DateTimeKind.Utc || endUtc == default || raster.LatestFrequencyObservation is not { } sync)
        {
            Volatile.Write(ref latestFrequencyObservation, null);
            return;
        }
        long age = samples - sync.SampleIndex;
        if (age is < 0 or > 240000)
        {
            Volatile.Write(ref latestFrequencyObservation, null);
            return;
        }
        if (current?.Session == session && current.SampleIndex == sync.SampleIndex && current.ManualHz == manualHz) return;
        if (manualHz != ManualCorrectionHz) return;
        Volatile.Write(ref latestFrequencyObservation, new SstvTimedFrequencyObservation(session, sync.SampleIndex,
            endUtc.AddSeconds(-age / 48000.0), sync.ShiftedOffsetHz - manualHz, manualHz));
    }
}
