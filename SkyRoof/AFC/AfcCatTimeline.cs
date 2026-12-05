using System;
using System.Collections.Generic;

namespace SkyRoof.AFC
{
  public enum AfcCatWriteSource { SatelliteModel, Afc, Operator, Calibration }

  /// <summary>
  /// Bounded CAT chronology. A request to write a frequency is NOT a readback
  /// acknowledgment. All readings are timestamped on the CAT polling thread,
  /// not when a delayed DSP result is delivered to WinForms.
  /// </summary>
  public sealed class AfcCatTimeline
  {
    private readonly object sync = new();
    private readonly Queue<(DateTime Utc, long CatHz)> readbacks = new();
    private readonly Queue<(DateTime Utc, long CatHz, AfcCatWriteSource Source)> requests = new();
    private long sequence;
    private double latencySeconds=.15;
    private long lastAcknowledgedHz;
    public double EstimatedLatencySeconds { get { lock(sync) return latencySeconds; } }
    public long RequestSequence { get { lock (sync) return sequence; } }

    public void RecordReadback(long catHz, DateTime utc)
    {
      if (catHz <= 0 || utc.Kind != DateTimeKind.Utc) return;
      lock (sync)
      {
        if(catHz!=lastAcknowledgedHz)
        {
          DateTime sent=default;
          foreach(var request in requests)
            if(request.CatHz==catHz&&request.Utc<=utc&&request.Utc>sent) sent=request.Utc;
          if(sent!=default&&(utc-sent).TotalSeconds<=2)
            latencySeconds=.8*latencySeconds+.2*Math.Clamp((utc-sent).TotalSeconds,0,1);
          lastAcknowledgedHz=catHz;
        }
        readbacks.Enqueue((utc, catHz));
        while (readbacks.Count > 256) readbacks.Dequeue();
      }
    }

    public long RecordRequest(long catHz, DateTime utc, AfcCatWriteSource source)
    {
      lock (sync)
      {
        requests.Enqueue((utc, catHz, source));
        while (requests.Count > 128) requests.Dequeue();
        return ++sequence;
      }
    }

    /// <summary>
    /// Return CAT state near the END of the IF PCM window. Future CAT reads
    /// cannot be used as historical evidence, and an old readback is not
    /// silently treated as current state.
    /// </summary>
    public bool TryReadbackAt(DateTime sampleUtc, out long catHz,
      double maximumAgeSeconds = 1.2)
      => TryReadbackAt(sampleUtc,out catHz,out _,maximumAgeSeconds);

    public bool TryReadbackAt(DateTime sampleUtc,out long catHz,out DateTime readUtc,
      double maximumAgeSeconds=1.2)
    {
      catHz = 0;
      readUtc=default;
      if (sampleUtc.Kind != DateTimeKind.Utc) return false;
      lock (sync)
      {
        DateTime newest = default;
        foreach (var entry in readbacks)
        {
          if (entry.Utc > sampleUtc || entry.Utc <= newest) continue;
          newest = entry.Utc;
          catHz = entry.CatHz;
        }
        if (newest == default ||
            (sampleUtc - newest).TotalSeconds > maximumAgeSeconds)
        {
          catHz = 0;
          return false;
        }
        readUtc=newest;
        return true;
      }
    }

    // Midpoint CAT coordinate with an uncertainty term for real tuning
    // transitions and requests not yet confirmed at the sample epoch.
    // Do not use later readbacks as the historical frequency itself.
    public bool TryWindowReadback(DateTime centerUtc, double windowSeconds,
      out long catHz, out double uncertaintyHz)
    {
      uncertaintyHz = 0;
      lock (sync)
      {
        if (!TryReadbackAt(centerUtc, out catHz)) return false;
        // Use the full reported aperture (keyed-CW support may be
        // asymmetric and conservatively wider than two seconds).
        double half = Math.Clamp(double.IsFinite(windowSeconds) ? windowSeconds / 2 : 0, 0, 4);
        DateTime start = centerUtc.AddSeconds(-half), end = centerUtc.AddSeconds(half);
        if (TryReadbackAt(start, out long first))
          uncertaintyHz = Math.Abs(first-catHz);
        DateTime lastRead = default;
        (DateTime Utc,long CatHz)? previous = null;
        foreach (var read in readbacks)
        {
          if (read.Utc <= centerUtc && read.Utc > lastRead) lastRead = read.Utc;
          if (read.Utc >= start && read.Utc <= end)
            uncertaintyHz = Math.Max(uncertaintyHz, Math.Abs(read.CatHz-catHz));
          // A new CAT value establishes only the latest possible transition
          // time. The change may have occurred anywhere since the last
          // read of the old value. Even a read after the aperture can
          // therefore expose uncertainty inside it; never replace the
          // historical center coordinate with that future read.
          if (previous is { } old && old.Utc < read.Utc && old.CatHz != read.CatHz &&
              old.Utc < end && read.Utc > start)
          {
            // A recorded write is a tighter earliest possible transition
            // for that requested frequency, not an execution timestamp.
            // Only use it if it is the sole intervening distinct request.
            DateTime earliest = old.Utc;
            bool conflicting = false;
            DateTime matching = default;
            foreach (var write in requests)
            {
              if (write.Utc <= old.Utc || write.Utc > read.Utc || write.CatHz == old.CatHz) continue;
              if (write.CatHz != read.CatHz) conflicting = true;
              else if (matching == default || write.Utc < matching) matching = write.Utc;
            }
            if (!conflicting && matching != default) earliest = matching;
            if (earliest < end)
              uncertaintyHz = Math.Max(uncertaintyHz,
                Math.Max(Math.Abs(old.CatHz-catHz),Math.Abs(read.CatHz-catHz)));
          }
          if (previous is null || read.Utc > previous.Value.Utc) previous = read;
        }
        foreach (var request in requests)
          if (request.Utc >= lastRead && request.Utc <= end)
            uncertaintyHz = Math.Max(uncertaintyHz, Math.Abs(request.CatHz-catHz));
        return true;
      }
    }

    /// <summary>
    /// Match a hardware readback to a request whose time PRECEDES that
    /// readback. Looking up requests against the later IF sample timestamp
    /// could incorrectly acknowledge a command with an older CAT read.
    /// </summary>
    public bool TryAttributedReadbackAt(DateTime sampleUtc,
      AfcCatWriteSource expected, out long catHz,
      double maximumAgeSeconds = 1.2, long frequencyToleranceHz = 3,
      DateTime notBeforeUtc = default)
    {
      catHz = 0;
      if (sampleUtc.Kind != DateTimeKind.Utc) return false;
      lock (sync)
      {
        DateTime readUtc = default;
        foreach (var read in readbacks)
          if (read.Utc <= sampleUtc && read.Utc > readUtc)
          {
            readUtc = read.Utc;
            catHz = read.CatHz;
          }
        if (readUtc == default ||
            (sampleUtc - readUtc).TotalSeconds > maximumAgeSeconds)
        {
          catHz = 0;
          return false;
        }
        foreach (var write in requests)
          if (write.Source == expected &&
              write.Utc >= notBeforeUtc && write.Utc <= readUtc &&
              (readUtc - write.Utc).TotalSeconds <= 4 &&
              Math.Abs(write.CatHz - catHz) <= frequencyToleranceHz)
            return true;
        return false;
      }
    }

    /// <summary>
    /// Diagnostic only: newest actual CAT RX read and its age. Not a
    /// substitute for TryReadbackAt when making IF/CAT control decisions.
    /// </summary>
    public bool TryLatestReadback(DateTime nowUtc, out long catHz,
      out double ageSeconds)
    {
      catHz = 0;
      ageSeconds = double.PositiveInfinity;
      if (nowUtc.Kind != DateTimeKind.Utc) return false;
      lock (sync)
      {
        DateTime newest = default;
        foreach (var entry in readbacks)
          if (entry.Utc <= nowUtc && entry.Utc > newest)
          {
            newest = entry.Utc;
            catHz = entry.CatHz;
          }
        if (newest == default) return false;
        ageSeconds = (nowUtc - newest).TotalSeconds;
        return true;
      }
    }

    /// <summary>
    /// Source attribution for CAT readback, bounded by a short temporal
    /// window. Never labels an arbitrary front-panel move as AFC.
    /// </summary>
    public AfcCatWriteSource? ExpectedWriteSource(long catHz, DateTime sampleUtc,
      long frequencyToleranceHz = 3)
    {
      lock (sync)
      {
        AfcCatWriteSource? source = null;
        foreach (var entry in requests)
          if (entry.Utc <= sampleUtc && (sampleUtc - entry.Utc).TotalSeconds <= 4 &&
              Math.Abs(entry.CatHz - catHz) <= frequencyToleranceHz)
            source = entry.Source;
        return source;
      }
    }

    public void Clear()
    {
      lock (sync)
      {
        readbacks.Clear();
        requests.Clear();
        latencySeconds=.15;
        lastAcknowledgedHz=0;
        sequence++;
      }
    }
  }
}
