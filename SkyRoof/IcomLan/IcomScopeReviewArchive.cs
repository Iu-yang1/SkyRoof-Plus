namespace SkyRoof
{
  // One immutable display checkpoint per second; acquisition and live
  // presentation continue independently of the review cursor.
  internal sealed class IcomScopeReviewArchive
  {
    private const int Capacity = 300;
    private readonly object gate = new();
    private readonly Queue<IcomScopeRenderSnapshot> snapshots = new();
    private int generation = -1;
    internal void Add(IcomScopeRenderSnapshot snapshot)
    {
      lock(gate)
      {
        if(generation!=snapshot.Generation) { snapshots.Clear(); generation=snapshot.Generation; }
        if(snapshot.Frame is not { SweepComplete: true } frame) return;
        if(snapshots.TryPeek(out _) && snapshots.Last().Frame is { } previous &&
          frame.TimestampUtc-previous.TimestampUtc<TimeSpan.FromSeconds(1)) return;
        snapshots.Enqueue(snapshot);
        while(snapshots.Count>Capacity || (snapshots.Count>1 &&
          frame.TimestampUtc-snapshots.Peek().Frame!.TimestampUtc>TimeSpan.FromMinutes(5))) snapshots.Dequeue();
      }
    }
    internal IcomScopeRenderSnapshot? At(DateTime utc,int expectedGeneration)
    {
      lock(gate)
      {
        if(expectedGeneration!=generation || snapshots.Count==0) return null;
        return snapshots.MinBy(s=>Math.Abs((s.Frame!.TimestampUtc-utc).Ticks));
      }
    }
  }
}
