using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

public sealed record Q65AutoRequest
{
    public string Call { get; init; } = "";
    public string Grid { get; init; } = "";
    public string Target { get; init; } = "";
    public int Attempts { get; init; } = 4;
    public long FrequencyHz { get; init; }
    public string? TrackingJobId { get; init; }
    public float Gain { get; init; } = 0.5f;
    public bool Odd { get; init; }
    public Q65RxConfiguration Rx { get; init; } = new();
}

public static class Q65AutoEndpoints
{
    public static void MapAutoQ65(this WebApplication app) =>
        app.MapPost("/api/v1/dsp/q65/auto", RunAsync)
            .RequireAuthorization(policy => policy.RequireRole("Operator", "Administrator"));

    private static Task RunAsync(Q65AutoRequest request, HttpContext context, StationDeviceBridge station) =>
        AutoQsoHttp.RunAttachedAsync(context, station, new AutoQsoStart
        {
            Mode = "Q65", Call = request.Call ?? "", Grid = request.Grid ?? "",
            Target = request.Target ?? "", Attempts = request.Attempts, FrequencyHz = request.FrequencyHz,
            TrackingJobId = request.TrackingJobId ?? "", Gain = request.Gain, Odd = request.Odd,
            Rx = request.Rx
        });
}
