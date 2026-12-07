using System;
using System.Threading;

namespace SkyRoof.SSTV;

internal sealed record SstvTimedFrequencyObservation(string Session, long SampleIndex, DateTime SampleUtc, double RawOffsetHz, int ManualHz, SstvIfModulation? IfModulation = null);

public sealed partial class SstvAudioReceiveSession
{
    private readonly record struct ObservationClock(DateTime EndUtc, long Samples, string Session,
        int ManualHz, int Version, SstvIfModulation? IfModulation);

    private void UpdateFrequencyObservation(SstvLiveRasterReceiver raster, ObservationClock clock)
    {
        var (endUtc, samples, session, manualHz, version, ifMode) = clock;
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
            endUtc.AddSeconds(-age / 48000.0), sync.ShiftedOffsetHz - manualHz, manualHz, ifMode));
    }
}
