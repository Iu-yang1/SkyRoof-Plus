namespace SkyRoof.Remote.Foundation.Digital;

public static class NativeDigitalSlotTiming
{
    public static long Next(long nowNs, int seconds, int startSamples12k, long delayMs, bool odd)
    {
        if (seconds is not (5 or 10 or 15 or 30 or 120) || startSamples12k < 0)
            throw new ArgumentException("Invalid native digital period.");
        long period = seconds * 1_000_000_000L;
        long offset = checked(startSamples12k * 1_000_000_000L / 12000 - delayMs * 1_000_000);
        long index = checked((nowNs + 3_000_000_000L - offset + period - 1) / period);
        if ((index % 2 == 1) != odd) index++;
        return checked(index * period + offset);
    }
}
