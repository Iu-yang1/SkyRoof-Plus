using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

public sealed partial class StationLogbookService
{
    public override async Task<ExternalReconcileResult> ReconcileExternal(ExternalReconcileRequest request, ServerCallContext context)
    {
        var settings = WavelogSettings.LoadAll().SingleOrDefault(p => p.Profile == request.ProfileId)
            ?? throw new RpcException(new Status(StatusCode.InvalidArgument, "Unknown Wavelog profile."));
        string resolution = request.Resolution.Length == 0 ? "preview" : request.Resolution;
        if (resolution is not ("preview" or "merge" or "local" or "remote") ||
            !Guid.TryParseExact(request.LocalId, "N", out _) || request.RemoteId < 0)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid reconciliation request."));
        var token = context.CancellationToken;
        await externalGate.WaitAsync(token);
        try
        {
            StationLogbookStore current;
            lock (gate) current = Store;
            using var handler = new HttpClientHandler { AllowAutoRedirect = false };
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
            return await new WavelogReconciler(current, settings, new WavelogProtocol(http, settings))
                .RunAsync(request, resolution, token);
        }
        catch (Exception error) when (error is HttpRequestException or System.Text.Json.JsonException or
            InvalidDataException or InvalidOperationException or KeyNotFoundException or FormatException)
        { throw new RpcException(new Status(StatusCode.FailedPrecondition,
            error is InvalidDataException ? error.Message : "Wavelog reconciliation response failed; no baseline advanced.")); }
        finally { externalGate.Release(); }
    }
}
