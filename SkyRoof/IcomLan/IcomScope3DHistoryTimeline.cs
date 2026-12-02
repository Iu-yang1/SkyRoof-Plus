namespace SkyRoof
{
  // Chronological coordinates derive from capture UTC, not the number of
  // rendered frames. An acquisition outage is not interpolated as RF.
  internal sealed record IcomScope3DHistoryTimeline(float[] Ages, bool[] ConnectToOlder, double Seconds)
  {
    internal static IcomScope3DHistoryTimeline Build(IcomScopeWaterfallSnapshot history)
    {
      int count = history.Rows.Length;
      var ages = new float[count];
      var connected = new bool[count];
      double period = Math.Clamp(history.SweepPeriod, 0.008, 0.25);
      if (history.Head < 0 || count == 0) return new(ages, connected, 0);
      var newest = history.Rows[history.Head].CapturedUtc;
      double elapsed = 0;
      DateTime? previous = newest;
      for (int i = 1; i < count; i++)
      {
        var stamp = history.Rows[(history.Head + i) % count].CapturedUtc;
        double delta = previous is DateTime a && stamp is DateTime b ? (a - b).TotalSeconds : period;
        connected[i - 1] = delta > 0 && delta <= Math.Max(0.25, 4 * period);
        double expected = elapsed + period;
        if (newest is DateTime n && stamp is DateTime time && time <= n)
          expected = Math.Max(elapsed + 0.000001, (n - time).TotalSeconds);
        elapsed = expected;
        ages[i] = (float)elapsed;
        previous = stamp;
      }
      double horizon = Math.Max((count - 1) * period, elapsed);
      if (horizon > 0)
        for (int i = 0; i < count; i++) ages[i] = (float)(ages[i] / horizon);
      return new(ages, connected, horizon);
    }
  }
}
