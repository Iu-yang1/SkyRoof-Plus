using System.Net.Http.Json;
using System.Text.Json;
using Grpc.Core;
using SkyRoof.Remote.Ipc;
using SkyRoof.RemoteDesktop;

internal static class NativeWanChecks
{
    internal static async Task RunAsync(Uri origin, string pipe, HttpClient admin, string viewerToken)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var ct = timeout.Token;
        using var invalid = StationIpcClient.ConnectRemote(origin, "invalid-token-for-test-only");
        await DeniedAsync(() => invalid.IdentifyAsync(ct));
        using var viewer = StationIpcClient.ConnectRemote(origin, viewerToken);
        if ((await viewer.ReadRadioAsync(ct)).ActualPtt)
            throw new InvalidOperationException("Unexpected RF before native WAN test.");
        await DeniedAsync(() => viewer.ManualPttAsync(DeviceOperation.DeviceManualBegin, "viewer", ct));
        await NativeSdrChecks.VerifyViewerAsync(viewer, ct);
        using var reply = await admin.PostAsJsonAsync("/api/v1/auth/tokens", new { name = "native-e2e" }, ct);
        reply.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await reply.Content.ReadAsStringAsync(ct));
        var raw = json.RootElement.GetProperty("token").GetString()!;
        var id = json.RootElement.GetProperty("id").GetGuid();
        using var local = new StationIpcClient(pipe);
        using var first = StationIpcClient.ConnectRemote(origin, raw);
        using var second = StationIpcClient.ConnectRemote(origin, raw);
        if ((await first.IdentifyAsync(ct)).InstanceId != (await local.IdentifyAsync(ct)).InstanceId)
            throw new InvalidOperationException("Native WAN attached to the wrong station.");
        await NativeSdrChecks.VerifyOperatorAsync(first, local, ct);
        try
        {
            var start = await first.ManualPttAsync(DeviceOperation.DeviceManualBegin, "native-transaction", ct);
            if (!first.OwnsPtt(start, "native-transaction"))
                throw new InvalidOperationException("Native WAN session ownership failed.");
            await second.ManualPttAsync(DeviceOperation.DeviceManualEnd, "native-transaction", ct);
            if (!(await local.ReadRadioAsync(ct)).ActualPtt)
                throw new InvalidOperationException("Other WAN session released the transmitter.");
            var finish = await first.ManualPttAsync(DeviceOperation.DeviceManualEnd, "native-transaction", ct);
            if (finish.ActualPtt) throw new InvalidOperationException("Native WAN release failed.");
        }
        finally { await first.ReleaseSessionAsync(ct); }
        using var revoked = await admin.DeleteAsync("/api/v1/auth/tokens/" + id, ct);
        revoked.EnsureSuccessStatusCode();
        await DeniedAsync(() => first.ReadRadioAsync(ct));
        Console.WriteLine("PASS: native HTTP/2 station identity, viewer denial, PTT ownership and token revocation.");
    }

    private static async Task DeniedAsync(Func<Task> action)
    {
        try { await action(); }
        catch (RpcException e) when (e.StatusCode is StatusCode.Unauthenticated or StatusCode.PermissionDenied) { return; }
        throw new InvalidOperationException("Native RPC accepted an unauthorized request.");
    }
}
