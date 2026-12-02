using SkyRoof.Remote.Foundation.Digital;
using SkyRoof.Remote.Ipc;
using SkyRoof.Remote.SignalBus;

namespace SkyRoof.Remote.Station;

public sealed partial class StationAutoQsoWorker
{
    private static NamedSignalRing? OpenResults(string mode)
    {
        if (mode == "WSPR") return null;
        var (key, fallback, slots) = mode switch
        {
            "FT4" => ("FT4", "skyroof-ft4-results", 32),
            "Q65" => ("Q65", "skyroof-q65-results", 32),
            _ => ("NATIVE_DIGITAL", "skyroof-native-digital-results", 64)
        };
        return new NamedSignalRing(Environment.GetEnvironmentVariable("SKYROOF_" + key + "_RESULTS_BUS") ?? fallback, slots, 32768);
    }

    private static Ft4QsoSequence? ValidateNative(AutoQsoStart request)
    {
        if (request.FrequencyHz <= 0 || !float.IsFinite(request.AudioHz) || request.AudioHz is <= 0 or >= 6000 ||
            request.Attempts < 1)
            throw new ArgumentException("Native automatic job requires TX frequency, audio frequency and positive attempts.");
        switch (request.Mode)
        {
            case "FT8":
                request.NativePeriodSeconds = 15;
                return Ft4QsoSequence.ForFt8(request.Call, request.Grid, request.Target, request.Attempts);
            case "MSK144":
                if (request.AudioHz != 1500 || request.NativePeriodSeconds is not (5 or 10 or 15 or 30))
                    throw new ArgumentException("MSK144 requires 1500 Hz TX audio and a valid T/R period.");
                return Ft4QsoSequence.ForMsk144(request.Call, request.Grid, request.Target, request.Attempts);
            case "WSPR":
                if (string.IsNullOrWhiteSpace(request.BeaconMessage) || request.BeaconIntervalSlots < 1)
                    throw new ArgumentException("WSPR requires a beacon message and positive interval in 120 second slots.");
                request.NativePeriodSeconds = 120;
                return null;
            default:
                throw new ArgumentException("Unknown automatic digital mode.");
        }
    }

    private async Task ConfigureNativeReceiverAsync(AutoQsoStart request, CancellationToken token)
    {
        var config = await radio.ConfigureNativeAsync(new NativeDigitalRxConfiguration
        {
            Mode = request.Mode, Enabled = true, PeriodSeconds = request.NativePeriodSeconds,
            RxHz = request.AudioHz, ToleranceHz = request.NativeToleranceHz == 0 ? 100 : request.NativeToleranceHz
        }, token);
        if (!config.Enabled || config.Mode != request.Mode || config.PeriodSeconds != request.NativePeriodSeconds)
            throw new InvalidDataException("Native DSP did not apply the requested RX profile.");
    }
}
