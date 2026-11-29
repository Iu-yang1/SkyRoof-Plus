using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

internal static partial class NativeDigitalEndpoints
{
    private sealed record AutomaticRequest
    {
        public string Mode { get; init; } = "FT8";
        public string Call { get; init; } = "";
        public string Grid { get; init; } = "";
        public string Target { get; init; } = "";
        public int Attempts { get; init; } = 4;
        public long FrequencyHz { get; init; }
        public float AudioHz { get; init; } = 1500;
        public float Gain { get; init; } = 0.5f;
        public bool Odd { get; init; }
        public int NativePeriodSeconds { get; init; } = 15;
        public float NativeToleranceHz { get; init; } = 100;
        public string BeaconMessage { get; init; } = "";
        public int BeaconIntervalSlots { get; init; } = 2;
    }

    private static Task RunAutomaticAsync(AutomaticRequest request, HttpContext context, StationDeviceBridge station)
    {
        string mode = request.Mode.ToUpperInvariant();
        if (mode is not ("FT8" or "MSK144" or "WSPR"))
        {
            context.Response.StatusCode = 400;
            return context.Response.WriteAsJsonAsync(new { error = "Choose FT8, MSK144 or WSPR." });
        }
        return AutoQsoHttp.RunAttachedAsync(context, station, new AutoQsoStart
        {
            Mode = mode, Call = request.Call, Grid = request.Grid, Target = request.Target,
            Attempts = request.Attempts, FrequencyHz = request.FrequencyHz, AudioHz = request.AudioHz,
            Gain = request.Gain, Odd = request.Odd, NativePeriodSeconds = request.NativePeriodSeconds,
            NativeToleranceHz = request.NativeToleranceHz, BeaconMessage = request.BeaconMessage,
            BeaconIntervalSlots = request.BeaconIntervalSlots
        });
    }
}
