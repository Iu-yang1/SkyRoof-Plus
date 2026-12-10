namespace SkyRoof;

// One instance per UTC parity. An epoch change or non-consecutive period
// invalidates the native spectra before any new sample is accumulated.
internal sealed class Q65AverageSequence
{
    private long lastSlot = long.MinValue;
    private long epoch = -1;
    private int count;

    internal (bool Reset, int Periods) Next(long slot, long generation)
    {
        bool reset = epoch != generation || lastSlot != slot - 2;
        count = reset ? 1 : Math.Min(count + 1, 8);
        epoch = generation;
        lastSlot = slot;
        return (reset, count);
    }
}
