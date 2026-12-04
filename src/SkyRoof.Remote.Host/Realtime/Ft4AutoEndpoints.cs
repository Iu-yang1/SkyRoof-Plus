namespace SkyRoof.Remote.Host.Realtime;

public sealed record Ft4AutoRequest
{
    public string Call { get; init; } = "";
    public string Grid { get; init; } = "";
    public string Target { get; init; } = "";
    public int Attempts { get; init; } = 4;
    public long FrequencyHz { get; init; }
    public string TrackingJobId { get; init; } = "";
    public float AudioHz { get; init; } = 1500;
    public float Gain { get; init; } = 0.5f;
    public bool Odd { get; init; }
}

public static class Ft4AutoEndpoints
{
    public static void MapAutoFt4(this WebApplication app) =>
        app.MapPost("/api/v1/dsp/ft4/auto", RunAsync)
            .RequireAuthorization(policy => policy.RequireRole("Operator", "Administrator"));

    private static Task RunAsync(Ft4AutoRequest request, HttpContext context, StationDeviceBridge station) =>
        AutoQsoHttp.RunAttachedAsync(context, station, new SkyRoof.Remote.Ipc.AutoQsoStart
        {
            Mode = "FT4", Call = request.Call ?? "", Grid = request.Grid ?? "",
            Target = request.Target ?? "", Attempts = request.Attempts, FrequencyHz = request.FrequencyHz,
            AudioHz = request.AudioHz, Gain = request.Gain, Odd = request.Odd, TrackingJobId = request.TrackingJobId ?? ""
        });
}
