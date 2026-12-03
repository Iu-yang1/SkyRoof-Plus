namespace SkyRoof
{
  // One immutable display checkpoint per second; acquisition and live
  // presentation continue independently of the review cursor.
  internal sealed class IcomScopeReviewArchive
  {
    private const int Capacity = 300;
    private readonly object gate = new();
    private sealed record Checkpoint(DateTime CapturedUtc,IcomScopeRenderSnapshot Snapshot);
    private readonly Queue<Checkpoint> snapshots = new();
    private int generation = -1;
    private DateTime? last;
    internal void Add(IcomScopeRenderSnapshot snapshot)
    {
      lock(gate)
      {
        if(generation!=snapshot.Generation) { snapshots.Clear(); last=null; generation=snapshot.Generation; }
        if(snapshot.Frame is not { SweepComplete: true } frame) return;
        if(last is DateTime previous && frame.TimestampUtc<previous)
        { snapshots.Clear(); last=null; }
        if(last is DateTime captured && frame.TimestampUtc-captured<TimeSpan.FromSeconds(1)) return;
        snapshots.Enqueue(new(frame.TimestampUtc,snapshot));
        last=frame.TimestampUtc;
        while(snapshots.Count>Capacity || (snapshots.Count>1 &&
          frame.TimestampUtc-snapshots.Peek().CapturedUtc>TimeSpan.FromMinutes(5))) snapshots.Dequeue();
      }
    }
    internal IcomScopeRenderSnapshot? At(DateTime utc,int expectedGeneration)
    {
      lock(gate)
      {
        if(expectedGeneration!=generation || snapshots.Count==0) return null;
        return snapshots.MinBy(s=>Math.Abs((s.CapturedUtc-utc).Ticks))?.Snapshot;
      }
    }
  }
}
