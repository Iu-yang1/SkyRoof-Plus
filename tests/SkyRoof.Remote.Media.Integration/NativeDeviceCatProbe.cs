using System.IO.Pipes;
using System.Security.Principal;
using Grpc.Core;
using Grpc.Net.Client;
using SkyRoof.Remote.Ipc;

internal static class NativeDeviceCatProbe
{
    public static async Task RunAsync(string pipe, FakeNativeIcomRadio fake, CancellationToken ct)
    {
        using var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (_, token) =>
            {
                var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut,
                    PipeOptions.Asynchronous, TokenImpersonationLevel.None);
                try { await client.ConnectAsync(3000, token); return client; }
                catch { await client.DisposeAsync(); throw; }
            }
        };
        using var channel = GrpcChannel.ForAddress("http://localhost",
            new GrpcChannelOptions { HttpHandler = handler });
        var cat = new StationDevice.StationDeviceClient(channel);
        var initial = await AwaitReadyAsync(cat, ct);
        Check(initial.RxFrequencyHz == 145_900_000 && initial.TxFrequencyHz == 435_650_000,
            "Native SAT readback did not distinguish MAIN/SUB.");
        Check(!initial.ActualPtt && initial.DigitalAutomationPaused && fake.CwStops == 1 && fake.LastCw.Length == 0,
            "Native CW restart recovery did not stop the orphan without replay.");
        await SendAsync(cat, new() { Operation = DeviceOperation.DeviceResumeDigitalTx }, ct);
        Console.WriteLine("PASS: native CW durable orphan recovery issues 17 FF, confirms RX and does not replay text.");
        var rx = await SendAsync(cat, new() { Operation = DeviceOperation.DeviceRxFrequency,
            FrequencyHz = 145_920_000 }, ct);
        Check(rx.RxFrequencyHz == 145_920_000 && rx.TxFrequencyHz == 435_650_000,
            "Native downlink tuning changed uplink.");
        var tx = await SendAsync(cat, new() { Operation = DeviceOperation.DeviceTxFrequency,
            FrequencyHz = 435_550_000 }, ct);
        Check(tx.RxFrequencyHz == 145_920_000 && tx.TxFrequencyHz == 435_550_000,
            "Native uplink tuning changed downlink.");
        await SendAsync(cat, new() { Operation = DeviceOperation.DeviceTxMode, Mode = "USB-D" }, ct);
        await CheckPttAsync(cat, fake, ct);
        await NativeTimedTxProbe.RunAsync(cat, fake, ct);
        await NativeTimedTxInterruptionProbe.RunAsync(cat, ct);
        await NativeCwProbe.RunAsync(cat, fake, ct);
        await CheckNormalModesAsync(cat, fake, ct);
        Console.WriteLine("PASS: independent native satellite CAT via Device IPC; MAIN/SUB and PTT ownership.");
    }

    private static async Task CheckNormalModesAsync(StationDevice.StationDeviceClient cat,
        FakeNativeIcomRadio fake, CancellationToken ct)
    {
        fake.SetOperatingMode(false, false);
        var simplex = await SendAsync(cat, new() { Operation = DeviceOperation.DeviceRxFrequency, FrequencyHz = 145_800_000 }, ct);
        Check(!simplex.SupportsDuplexFrequencies && simplex.RxFrequencyHz == 145_800_000 &&
            simplex.TxFrequencyHz == simplex.RxFrequencyHz, "Simplex did not share the selected VFO.");
        var mode = await SendAsync(cat, new() { Operation = DeviceOperation.DeviceTxMode, Mode = "USB-D" }, ct);
        Check(mode.RxMode == "USB-D" && mode.TxMode == "USB-D", "Simplex mode did not share selected VFO.");
        fake.SetOperatingMode(false, true);
        var split = await SendAsync(cat, new() { Operation = DeviceOperation.DeviceTxFrequency, FrequencyHz = 145_950_000 }, ct);
        Check(split.SupportsDuplexFrequencies && split.RxFrequencyHz == 145_800_000 &&
            split.TxFrequencyHz == 145_950_000, "Split TX changed selected RX VFO.");
        mode = await SendAsync(cat, new() { Operation = DeviceOperation.DeviceTxMode, Mode = "LSB-D" }, ct);
        Check(mode.RxMode == "USB-D" && mode.TxMode == "LSB-D", "Split TX mode changed RX.");
        var watch = await SendAsync(cat, new() { Operation = DeviceOperation.DeviceSetDualwatch, DualwatchEnabled = true }, ct);
        Check(watch.HasDualwatchEnabled && watch.DualwatchEnabled, "Dualwatch ON readback failed.");
        watch = await SendAsync(cat, new() { Operation = DeviceOperation.DeviceSetDualwatch, DualwatchEnabled = false }, ct);
        Check(watch.HasDualwatchEnabled && !watch.DualwatchEnabled, "Dualwatch OFF readback failed.");
        await CheckSplitToneAsync(cat, fake, ct);
        fake.SetRepeater(0x11);
        var repeat = await SendAsync(cat, new() { Operation = DeviceOperation.DeviceTxFrequency, FrequencyHz = 145_200_000 }, ct);
        Check(repeat.RxFrequencyHz == 145_800_000 && repeat.TxFrequencyHz == 145_200_000 &&
            repeat.OperatingPath == "DUP-" && !repeat.SupportsDuplexFrequencies, "DUP offset write or readback failed.");
        fake.SetRepeater(0x12);
        repeat = await SendAsync(cat, new() { Operation = DeviceOperation.DeviceTxFrequency, FrequencyHz = 146_400_000 }, ct);
        Check(repeat.TxFrequencyHz == 146_400_000 && repeat.OperatingPath == "DUP+", "DUP+ readback failed.");
        fake.SetOperatingMode(true, false);
        Console.WriteLine("PASS: native CI-V SAT/simplex/split switching and independent split frequency/mode.");
    }

    private static async Task CheckSplitToneAsync(StationDevice.StationDeviceClient cat,
        FakeNativeIcomRadio fake, CancellationToken ct)
    {
        await SendAsync(cat, new() { Operation = DeviceOperation.DeviceTxMode, Mode = "FM" }, ct);
        var tone = await SendAsync(cat, new() { Operation = DeviceOperation.DeviceSetCtcss, CtcssTenthsHz = 670 }, ct);
        Check(tone.CtcssApplyState == "last-readback-confirmed" && fake.TxTone670 && fake.RxToneUnchanged &&
            tone.RxFrequencyHz == 145_800_000 && tone.TxFrequencyHz == 145_950_000 && !tone.ActualPtt,
            "Native SPLIT tone did not preserve RX VFO and restore frequencies.");
        int before = fake.ToneWrites;
        var command = new DeviceCommand { Operation = DeviceOperation.DeviceManualBegin,
            TransactionId = "native-split-tone", SessionId = "operator", Mode = "FM",
            FrequencyHz = 145_950_000, AudioSource = "LAN" };
        try
        {
            var keyed = await SendAsync(cat, command, ct);
            Check(keyed.ActualPtt && fake.ToneWrites == before + 1 && fake.TxTone670 && fake.RxToneUnchanged,
                "FM PTT did not reassert the split TX tone before keying.");
        }
        finally
        {
            command.Operation = DeviceOperation.DeviceManualEnd;
            await SendAsync(cat, command, ct);
        }
        var off = await SendAsync(cat, new() { Operation = DeviceOperation.DeviceSetCtcss, CtcssTenthsHz = 0 }, ct);
        Check(!off.ActualPtt && off.CtcssApplyState == "last-readback-confirmed" && fake.TxToneOff && fake.RxToneUnchanged,
            "Native split CTCSS OFF changed RX or did not confirm TX tone disable.");
        Console.WriteLine("PASS: real Device IPC SPLIT CTCSS and pre-PTT reassert, RX VFO preservation, OFF.");
    }

    private static async Task<DeviceSnapshot> AwaitReadyAsync(
        StationDevice.StationDeviceClient cat, CancellationToken ct)
    {
        while (true)
        {
            try { return await cat.ReadbackAsync(new DeviceReadbackRequest(),
                deadline: DateTime.UtcNow.AddSeconds(5), cancellationToken: ct); }
            catch (RpcException error) when (error.StatusCode is StatusCode.Unavailable or StatusCode.DeadlineExceeded)
            { await Task.Delay(100, ct); }
        }
    }

    private static async Task CheckPttAsync(StationDevice.StationDeviceClient cat, FakeNativeIcomRadio fake, CancellationToken ct)
    {
        var begin = new DeviceCommand { Operation = DeviceOperation.DeviceManualBegin,
            TransactionId = "native-test", SessionId = "operator", FrequencyHz = 435_550_000,
            Mode = "USB-D", AudioSource = "LAN" };
        var asserted = await SendAsync(cat, begin, ct);
        Check(asserted.ActualPtt && asserted.ActiveTransactionId == begin.TransactionId,
            "Native PTT assertion not owned.");
        await NativeTxOwnershipProbe.RunAsync(cat, fake, begin, asserted, ct);
        begin.TransactionId = "native-takeover";
        begin.SessionId = "operator-2";
        begin.Operation = DeviceOperation.DeviceManualEnd;
        var released = await SendAsync(cat, begin, ct);
        Check(!released.ActualPtt && released.ActiveTransactionId.Length == 0,
            "Native PTT release not confirmed.");
        await NativeTxOwnershipProbe.AssertRejectedAsync(cat, begin, released.TransactionEpoch, ct);
    }

    private static async Task<DeviceSnapshot> SendAsync(StationDevice.StationDeviceClient cat,
        DeviceCommand command, CancellationToken ct) =>
        await cat.ExecuteAsync(command, deadline: DateTime.UtcNow.AddSeconds(8), cancellationToken: ct);

    private static void Check(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
    }
}
