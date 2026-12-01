using Grpc.Core;
using SkyRoof.RemoteDesktop;
using SkyRoof.Remote.Ipc;

internal static class NativeSdrChecks
{
    private static SdrCaptureRequest Request() => new() { CenterHz = 435000000, ChannelHz = 435000000, SampleRate = 1000000 };

    internal static async Task VerifyViewerAsync(IStationClient viewer, CancellationToken token)
    {
        if ((await viewer.ReadSdrAsync(token)).Configured) throw new InvalidOperationException("Unexpected configured SDR fixture.");
        await ExpectAsync(() => viewer.StartSdrAsync(Request(), token), StatusCode.PermissionDenied);
        await ExpectAsync(() => viewer.StopSdrAsync(token), StatusCode.PermissionDenied);
    }

    internal static async Task VerifyOperatorAsync(IStationClient remote, IStationClient local, CancellationToken token)
    {
        if ((await remote.ReadSdrAsync(token)).State != (await local.ReadSdrAsync(token)).State)
            throw new InvalidOperationException("Native and local SDR state differ.");
        var invalid = Request();
        invalid.ChannelHz = 450000000;
        await ExpectAsync(() => remote.StartSdrAsync(invalid, token), StatusCode.InvalidArgument);
        await ExpectAsync(() => remote.StartSdrAsync(Request(), token), StatusCode.FailedPrecondition);
        if ((await remote.StopSdrAsync(token)).Running) throw new InvalidOperationException("Unconfigured SDR unexpectedly running.");
        Console.WriteLine("PASS: native SDR readback, viewer authorization, tuning validation and stop.");
    }

    private static async Task ExpectAsync(Func<Task> action, StatusCode code)
    {
        try { await action(); }
        catch (RpcException e) when (e.StatusCode == code) { return; }
        throw new InvalidOperationException("Expected SDR RPC status " + code);
    }
}
