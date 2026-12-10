namespace SkyRoof.Remote.Host.Realtime;

internal static class NativeStationRpcEndpoints
{
    internal static void MapNativeStationRpc(this WebApplication app)
    {
        app.MapGrpcService<NativeStationDevice>().RequireAuthorization(policy => policy.RequireAuthenticatedUser().RequireClaim("skyroof_credential"));
        app.MapGrpcService<NativeDeviceRotator>().RequireAuthorization(policy => policy.RequireAuthenticatedUser().RequireClaim("skyroof_credential"));
        app.MapGrpcService<NativeStationTracking>().RequireAuthorization(policy => policy.RequireAuthenticatedUser().RequireClaim("skyroof_credential"));
        app.MapGrpcService<NativeStationTrackingJobs>().RequireAuthorization(policy => policy.RequireAuthenticatedUser().RequireClaim("skyroof_credential"));
        app.MapGrpcService<NativeStationCatalog>().RequireAuthorization(policy => policy.RequireAuthenticatedUser().RequireClaim("skyroof_credential"));
        app.MapGrpcService<NativeStationRuntime>().RequireAuthorization(policy => policy.RequireAuthenticatedUser().RequireClaim("skyroof_credential"));
        app.MapGrpcService<NativeStationLogbook>().RequireAuthorization(policy => policy.RequireAuthenticatedUser().RequireClaim("skyroof_credential"));
        app.MapGrpcService<NativeStationSstvLibrary>().RequireAuthorization(policy => policy.RequireAuthenticatedUser().RequireClaim("skyroof_credential"));
        app.MapGrpcService<NativeStationArica2>().RequireAuthorization(policy => policy.RequireAuthenticatedUser().RequireClaim("skyroof_credential"));
        app.MapGrpcService<NativeStationAfc>().RequireAuthorization(policy => policy.RequireAuthenticatedUser().RequireClaim("skyroof_credential"));
        app.MapGrpcService<NativeStationAfcCapture>().RequireAuthorization(policy => policy.RequireAuthenticatedUser().RequireClaim("skyroof_credential"));
        app.MapGrpcService<NativeDspWaveform>().RequireAuthorization(policy => policy.RequireAuthenticatedUser().RequireClaim("skyroof_credential"));
        app.MapGrpcService<NativeStationSdr>().RequireAuthorization(policy => policy.RequireAuthenticatedUser().RequireClaim("skyroof_credential"));
        app.MapGrpcService<NativeStationSignals>().RequireAuthorization(policy => policy.RequireAuthenticatedUser().RequireClaim("skyroof_credential"));
        app.MapGrpcService<NativeStationAutoQso>().RequireAuthorization(policy => policy.RequireAuthenticatedUser().RequireClaim("skyroof_credential"));
        app.MapGrpcService<NativeStationRecorder>().RequireAuthorization(policy => policy.RequireAuthenticatedUser().RequireClaim("skyroof_credential"));
        app.MapGrpcService<NativeStationTelemetryReplay>().RequireAuthorization(policy => policy.RequireAuthenticatedUser().RequireClaim("skyroof_credential"));
    }
}
