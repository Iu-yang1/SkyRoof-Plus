namespace SkyRoof
{
  // A fixed time scale is independent of ring occupancy, estimated cadence,
  // and the oldest surviving row. A gap is not synthetic RF.
  internal sealed record IcomScope3DHistoryTimeline(float[] Ages, bool[] ConnectToOlder, double Seconds)
  {
    internal static IcomScope3DHistoryTimeline Build(IcomScopeWaterfallSnapshot history)
    {
      int count = history.Rows.Length;
      var ages = new float[count];
      var connected = new bool[count];
      double horizon = Math.Max(1, (count - 1) / 30.0);
      if (history.Head < 0 || count == 0) return new(ages, connected, horizon);
      double period = Math.Clamp(history.SweepPeriod, 0.008, 0.25);
      var newest = history.Rows[history.Head].CapturedUtc;
      double elapsed = 0;
      DateTime? previous = newest;
      for (int i = 1; i < count; i++)
      {
        var older = history.Rows[(history.Head + i) % count];
        var recent = history.Rows[(history.Head + i - 1) % count];
        var stamp = older.CapturedUtc;
        double delta = previous is DateTime a && stamp is DateTime b ? (a - b).TotalSeconds : period;
        connected[i - 1] = recent.First < recent.End && older.First < older.End &&
          delta > 0 && delta <= Math.Max(0.25, 4 * period);
        elapsed = newest is DateTime n && stamp is DateTime t
          ? Math.Max(elapsed + 0.000001, (n - t).TotalSeconds) : elapsed + period;
        ages[i] = (float)(elapsed / horizon);
        previous = stamp;
      }
      return new(ages, connected, horizon);
    }

    internal double LagSeconds(IcomScopeWaterfallSnapshot history, double lag)
    {
      double interval = Ages.Length > 1 && ConnectToOlder[0] ? Ages[1] * Seconds : 0;
      return Math.Clamp(lag, 0, 1) * interval;
    }
  }

  internal readonly record struct IcomScope3DGroup(int First, int Count, float Age, bool ConnectToOlder);

  // Power-of-two time buckets are anchored to absolute sweep numbers, not
  // the moving head. A peak survives until its own bucket leaves the view.
  internal sealed record IcomScope3DMesh(int Columns, IcomScope3DGroup[] Groups, double Seconds, float Lag)
  {
    internal static IcomScope3DMesh Build(IcomScopeWaterfallSnapshot history, Rectangle rect,
      (float Start, float End) range, double lag = 0)
    {
      var timeline = IcomScope3DHistoryTimeline.Build(history);
      int columns = Math.Clamp(Math.Min((int)Math.Ceiling((range.End-range.Start)*474)+1,
        Math.Max(2, rect.Width)), 2, 475);
      float shift = (float)(timeline.LagSeconds(history, lag) / timeline.Seconds);
      if (history.Head < 0) return new(columns, [], timeline.Seconds, shift);
      int rows = history.Rows.Length;
      int stride = 1, budget = Math.Clamp(rect.Height / 2, 48, 240);
      while ((rows + stride - 1) / stride > budget) stride *= 2;
      var groups = new List<IcomScope3DGroup>();
      for (int first = 0; first < rows;)
      {
        if (timeline.Ages[first] - shift > 1 && (first == 0 || timeline.Ages[first-1] - shift > 1)) break;
        int end = first+1;
        long bucket = (history.SweepNumber - first) / stride;
        while (end < rows && timeline.ConnectToOlder[end-1] &&
               (history.SweepNumber-end)/stride == bucket) end++;
        groups.Add(new(first, end-first, timeline.Ages[first],
          end < rows && timeline.ConnectToOlder[end-1]));
        first=end;
      }
      return new(columns, groups.ToArray(), timeline.Seconds, shift);
    }

    internal bool TrySample(IcomScopeWaterfallSnapshot history, int group, int column,
      (float Start, float End) range, out float level)
    {
      float x = column / (Columns-1f);
      float bin = (range.Start+(range.End-range.Start)*x)*474;
      float width = (range.End-range.Start)*474/(Columns-1);
      var item = Groups[group];
      bool valid = false;
      level = 0;
      for (int j=0;j<item.Count;j++)
      {
        var row=history.Rows[(history.Head+item.First+j)%history.Rows.Length];
        if (IcomScope3DProjection.TrySample(row,bin,out float sample))
        { valid=true; level=Math.Max(level,sample); }
        if (width <= 1.001f) continue;
        int first=(int)Math.Ceiling(bin-width/2-row.EffectiveOffset);
        int last=(int)Math.Floor(bin+width/2-row.EffectiveOffset);
        for (int i=Math.Max(first,row.First);i<=Math.Min(last,row.End-1);i++)
        { valid=true; level=Math.Max(level,IcomScope3DProjection.DisplayLevel(row.Samples[i],row.Floor)); }
      }
      return valid;
    }
  }
}
