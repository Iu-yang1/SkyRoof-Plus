using System;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.SSTV;

internal static class SstvRfTuneGeometry
{
    internal static int Side(string mode) => mode.ToUpperInvariant() switch
    {
        "USB" or "USB-D" or "USBD" => 1,
        "LSB" or "LSB-D" or "LSBD" => -1,
        _ => 0
    };

    internal static double Resolve(double dialHz, double rawOffsetHz, int side)
    {
        double rf = dialHz + side * rawOffsetHz;
        if (side is not (1 or -1) || !double.IsFinite(rf) || dialHz <= 0 || rf <= 0)
            throw new InvalidOperationException("No coherent SSTV SSB RF coordinate.");
        return rf;
    }

    internal static (double Rf, long UtcMs) FromReadbacks(SstvTimedFrequencyObservation observation,
        double delayMs, DeviceSnapshot before, DeviceSnapshot after)
    {
        if (!double.IsFinite(delayMs) || delayMs is < 0 or > 10000)
            throw new ArgumentException("Enter measured AF path delay.");
        long utc = new DateTimeOffset(observation.SampleUtc.AddMilliseconds(-delayMs)).ToUnixTimeMilliseconds();
        int side = Side(before.RxMode);
        if (side == 0 || before.RxMode != after.RxMode ||
            before.TransactionEpoch != after.TransactionEpoch || before.ActualPtt || after.ActualPtt ||
            before.ActiveTransactionId.Length != 0 || after.ActiveTransactionId.Length != 0 ||
            before.RxReadbackUtcMilliseconds <= 0 || utc < before.RxReadbackUtcMilliseconds ||
            utc > after.RxReadbackUtcMilliseconds ||
            after.RxReadbackUtcMilliseconds - before.RxReadbackUtcMilliseconds > 15000 ||
            after.RxFrequencyHz <= 0 ||
            Math.Abs((double)after.RxFrequencyHz - before.RxFrequencyHz) > Math.Max(5, Math.Abs(observation.RawOffsetHz)*.25))
            throw new InvalidOperationException("No coherent CAT readback for SSTV sync. FM pitch is not RF offset.");
        return (Resolve(before.RxFrequencyHz, observation.RawOffsetHz, side), utc);
    }
}
