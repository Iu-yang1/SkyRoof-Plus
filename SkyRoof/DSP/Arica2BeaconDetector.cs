namespace SkyRoof.Telemetry;

/// <summary>Identified CW lane plus a silence interval. Returns an estimated beacon
/// end, never a transmission authorization. Reset on discontinuity/target changes.</summary>
public sealed class Arica2BeaconDetector
{
    private string? lane;
    private DateTimeOffset? lastTone, previousSample;
    private bool emitted;
    public void Reset() { lane = null; lastTone = previousSample = null; emitted = false; }

    public DateTimeOffset? Observe(string laneId, bool identified, bool tone,
        DateTimeOffset sampleEnd)
    {
        if (previousSample is DateTimeOffset previous &&
            (sampleEnd < previous || sampleEnd - previous > TimeSpan.FromSeconds(2))) Reset();
        previousSample = sampleEnd;
        if (tone)
        {
            if (!identified && lane != laneId) return null;
            if (lane != laneId || lastTone is null || sampleEnd - lastTone.Value > TimeSpan.FromSeconds(1.5))
                emitted = false;
            lane = laneId;
            lastTone = sampleEnd;
            return null;
        }
        if (lane != laneId || lastTone is not DateTimeOffset end || emitted ||
            sampleEnd - end < TimeSpan.FromSeconds(1.5)) return null;
        emitted = true;
        return end;
    }
}
