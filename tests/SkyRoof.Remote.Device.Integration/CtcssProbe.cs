using Grpc.Core;
using SkyRoof.Remote.Ipc;

internal static class CtcssProbe
{
    internal static async Task RunAsync(StationDevice.StationDeviceClient client, FakeRigctld rig)
    {
        var change = new DeviceCommand { Operation = DeviceOperation.DeviceSetCtcss, CtcssTenthsHz = 670 };
        var tone = await client.ExecuteAsync(change);
        if (tone.ConfiguredCtcssTenthsHz != 670 || tone.ActualPtt)
            throw new InvalidDataException("CTCSS policy unexpectedly asserted PTT.");
        int before = rig.Count("C 670");
        var tx = new DeviceCommand { Operation = DeviceOperation.DeviceManualBegin,
            TransactionId = "ctcss-test", SessionId = "ctcss-test", Mode = "FM", FrequencyHz = tone.TxFrequencyHz };
        var keyed = await client.ExecuteAsync(tx);
        if (!keyed.ActualPtt || rig.Count("C 670") != before + 1 ||
            keyed.CtcssApplyState != "last-command-acknowledged")
            throw new InvalidDataException("SkyCAT did not reassert the tone immediately before FM PTT.");
        tx.Operation = DeviceOperation.DeviceManualEnd;
        await client.ExecuteAsync(tx);
        change.CtcssTenthsHz = 0;
        var off = await client.ExecuteAsync(change);
        if (!off.HasConfiguredCtcssTenthsHz || off.ConfiguredCtcssTenthsHz != 0 || rig.Count("U TONE 0") == 0)
            throw new InvalidDataException("Explicit TX tone disable failed.");
        change.CtcssTenthsHz = 999;
        try { await client.ExecuteAsync(change); throw new InvalidOperationException("Invalid tone accepted."); }
        catch (RpcException error) when (error.StatusCode == StatusCode.InvalidArgument) { }
        Console.WriteLine("PASS: CTCSS explicit policy, SkyCAT command acknowledgement, FM pre-PTT reassert and OFF.");
    }
}
