using SkyRoof.Remote.Ipc;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Transport.NamedPipes;
using SkyRoof.Remote.Station;
using SkyRoof.Orbit.Contracts;

if (!OperatingSystem.IsWindows())
    throw new PlatformNotSupportedException("Station Core uses Windows Named Pipes.");
var stationPipe = Environment.GetEnvironmentVariable("SKYROOF_STATION_PIPE")
    ?? "skyroof-station-core";
var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseNamedPipes(options =>
{
    var security = WindowsPipeAccessPolicy.Create("SKYROOF_STATION_PIPE_CLIENT_SIDS");
    options.CurrentUserOnly = security is null;
    if (security is not null) options.PipeSecurity = security;
});
builder.WebHost.ConfigureKestrel(k =>
{
    k.Limits.MaxRequestBodySize = StationRpcLimits.MessageBytes + 5L;
    k.ListenNamedPipe(stationPipe, options => options.Protocols = HttpProtocols.Http2);
});
builder.Services.AddGrpc(options => options.MaxReceiveMessageSize = StationRpcLimits.MessageBytes);
builder.Services.AddSingleton<DeviceControlForwarder>();
builder.Services.AddSingleton<DspControlForwarder>();
builder.Services.AddSingleton(_ => new ReplayRecordingStore(
    Environment.GetEnvironmentVariable("SKYROOF_REPLAY_DIRECTORY") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SkyRoof", "Remote", "telemetry-replay"),
    name =>
    {
        if (Path.GetFileName(name) != name)
            throw new Grpc.Core.RpcException(new Grpc.Core.Status(Grpc.Core.StatusCode.InvalidArgument, "Invalid station recording name."));
        string path = Path.Combine(StationRecordingFiles.DirectoryPath, name);
        if (!File.Exists(path) || !StationRecordingFiles.IsStationFile(path))
            throw new Grpc.Core.RpcException(new Grpc.Core.Status(Grpc.Core.StatusCode.NotFound, "Station recording unavailable."));
        return path;
    }));
builder.Services.AddSingleton<StationSdrService>();
builder.Services.AddSingleton<IOrbitBackend>(_ => StationOrbitBackend.Create());
builder.Services.AddSingleton<OrbitTrackingCalculator>();
builder.Services.AddSingleton<TrackingService>();
builder.Services.AddSingleton<StationCatalogCache>();
builder.Services.AddSingleton<TrackingJobStore>();
builder.Services.AddSingleton<StationRuntimeService>();
builder.Services.AddSingleton<StationLogbookService>();
builder.Services.AddSingleton<StationSstvLibraryService>();
builder.Services.AddHostedService<WavelogSyncWorker>();
builder.Services.AddSingleton<StationAutoQsoWorker>();
builder.Services.AddHostedService(p => p.GetRequiredService<StationAutoQsoWorker>());
builder.Services.AddSingleton<StationRecordingWorker>();
builder.Services.AddHostedService(p => p.GetRequiredService<StationRecordingWorker>());
builder.Services.AddSingleton<TrackingJobRunner>();
builder.Services.AddSingleton<Arica2StationRuntime>();
builder.Services.AddHostedService(p => p.GetRequiredService<Arica2StationRuntime>());
builder.Services.AddSingleton<StationAfcCaptureWorker>();
builder.Services.AddHostedService(p => p.GetRequiredService<StationAfcCaptureWorker>());
builder.Services.AddHostedService(p => p.GetRequiredService<TrackingJobRunner>());
builder.Services.AddHostedService<IssOemRefreshService>();
builder.Services.AddHostedService<StationCatalogRefreshService>();
var app = builder.Build();
if (!string.Equals(Environment.GetEnvironmentVariable("SKYROOF_ORBIT_BACKEND"),
    "sgpnet", StringComparison.OrdinalIgnoreCase))
    await StationOrekitEopBootstrap.RefreshAsync(StationOrbitBackend.DataDirectory(), app.Logger);

app.Logger.LogInformation("Station orbit backend: {Backend}", app.Services.GetRequiredService<IOrbitBackend>().BackendId);
app.MapGrpcService<DeviceControlForwarder>();
app.MapGrpcService<DspControlForwarder>();
app.MapGrpcService<StationTelemetryReplayService>();
app.MapGrpcService<StationSdrService>();
app.MapGrpcService<StationSignalService>();
app.MapGrpcService<StationRecorderService>();
app.MapGrpcService<StationAutoQsoService>();
app.MapGrpcService<TrackingService>();
app.MapGrpcService<StationCatalogService>();
app.MapGrpcService<TrackingJobsService>();
app.MapGrpcService<StationRuntimeService>();
app.MapGrpcService<StationLogbookService>();
app.MapGrpcService<StationSstvLibraryService>();
app.MapGrpcService<StationArica2Service>();
app.MapGrpcService<StationAfcService>();
app.MapGrpcService<StationAfcCaptureService>();
app.MapGrpcService<RotatorControlForwarder>();
app.Logger.LogInformation("Station Core listening on {Pipe}", stationPipe);
await app.RunAsync();
