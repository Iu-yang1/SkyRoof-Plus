using SkyRoof.Remote.Ipc;
using SkyRoof.RemoteDesktop;

internal static class UnifiedDesktopTransportChecks
{
    internal static async Task RunAsync(IStationClient local, IStationClient remote)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        await RadioAsync(local, remote, ct);
        await RotatorAsync(local, remote, ct);
        var localTracking = await local.TrackingAsync(ct);
        var remoteTracking = await remote.TrackingAsync(ct);
        Require(localTracking.JobId == remoteTracking.JobId && localTracking.Running == remoteTracking.Running,
            "Unified tracking state differs by transport.");
        var query = new QsoSearch { Call = "W1AW", Limit = 10 };
        var localLog = await local.SearchQsoAsync(query, ct);
        var remoteLog = await remote.SearchQsoAsync(query, ct);
        Require(localLog.Records.Count > 0 && localLog.Records.SequenceEqual(remoteLog.Records),
            "Unified logbook did not return the same persisted records.");
        Console.WriteLine("PASS: production IStationClient IPC/HTTP2 cross-transport CAT, rotator, tracking and durable logbook.");
    }

    private static async Task RadioAsync(IStationClient local, IStationClient remote, CancellationToken ct)
    {
        var before = await local.ReadRadioAsync(ct);
        var remoteBefore = await remote.ReadRadioAsync(ct);
        Require(!before.ActualPtt && !remoteBefore.ActualPtt &&
            before.RxFrequencyHz == remoteBefore.RxFrequencyHz &&
            before.TxFrequencyHz == remoteBefore.TxFrequencyHz &&
            before.RxMode == remoteBefore.RxMode && before.TxMode == remoteBefore.TxMode,
            "Unified initial radio state differs.");
        try
        {
            var changed = before.RxFrequencyHz + 1000;
            await remote.SetRadioAsync(DeviceOperation.DeviceRxFrequency, changed, "", ct);
            Require((await local.ReadRadioAsync(ct)).RxFrequencyHz == changed, "Remote tune not visible in local workspace.");
        }
        finally
        {
            await local.SetRadioAsync(DeviceOperation.DeviceRxFrequency, before.RxFrequencyHz, "", CancellationToken.None);
        }
        Require((await remote.ReadRadioAsync(ct)).RxFrequencyHz == before.RxFrequencyHz, "Local tune not visible in remote workspace.");
    }

    private static async Task RotatorAsync(IStationClient local, IStationClient remote, CancellationToken ct)
    {
        var before = await local.ReadRotatorAsync(ct);
        Require(before.HasPosition, "Fake rotator initial position missing.");
        try
        {
            var pointed = await remote.PointAsync(12, 5, ct);
            var readback = await local.ReadRotatorAsync(ct);
            Require(pointed.ReadbackFresh && readback.ReadbackFresh &&
                Math.Abs(readback.AzimuthDegrees - 12) < .001 && Math.Abs(readback.ElevationDegrees - 5) < .001,
                "Remote rotator point not visible in local workspace.");
        }
        finally
        {
            await local.PointAsync(before.AzimuthDegrees, before.ElevationDegrees, CancellationToken.None);
            Require((await remote.StopAsync(CancellationToken.None)).StopTransmitted, "Remote STOP did not reach fake rotator.");
        }
        var restored = await remote.ReadRotatorAsync(ct);
        Require(restored.ReadbackFresh &&
            Math.Abs(restored.AzimuthDegrees - before.AzimuthDegrees) < .001 &&
            Math.Abs(restored.ElevationDegrees - before.ElevationDegrees) < .001,
            "Local rotator restore not visible in remote workspace.");
    }

    private static void Require(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
    }
}
