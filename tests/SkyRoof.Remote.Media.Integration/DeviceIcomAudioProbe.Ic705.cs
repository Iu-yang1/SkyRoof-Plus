using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using Grpc.Core;
using Grpc.Net.Client;
using SkyRoof.Remote.Ipc;

internal static partial class DeviceIcomAudioProbe
{
    public static async Task RunIc705Async(string deviceDll, string mediaPipe, string suffix,
        NativeFt4ProcessPaths? paths)
    {
        using var fake = new FakeNativeIcomRadio { IsIc705 = true };
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = deadline.Token;
        string journal = Path.Combine(Path.GetTempPath(), "skyroof-ic705-" + suffix + ".json");
        string timedDir = Path.Combine(Path.GetTempPath(), "skyroof-ic705-timed-" + suffix);
        var info = CreateDeviceProcess(deviceDll, mediaPipe, suffix + "-705", journal, timedDir, fake);
        info.Environment["SKYROOF_PTT_LEASE_TIMEOUT_MS"] = "60000";
        string pipe = info.Environment["SKYROOF_DEVICE_PIPE"]!;
        using var first = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var second = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task radio = fake.RunAsync(first.Token);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("IC-705 Device start failed.");
        using var channel = OpenIc705Channel(pipe);
        var cat = new StationDevice.StationDeviceClient(channel);
        try
        {
            var initial = await AwaitIc705Async(cat, ct);
            await VerifyIc705ParametersAsync(cat, ct);
            await InjectLostPttAckAsync(cat, fake, journal, ct);
            first.Cancel();
            await StopRadioAsync(radio, first.Token);
            // The Device process must reconnect to the same radio; its hardware
            // remains keyed until a new grant releases the durable orphan.
            radio = fake.RunAsync(second.Token);
            var recovered = await AwaitIc705Async(cat, ct);
            VerifyIc705Recovery(recovered, initial, fake, journal);
            var retained = await cat.ReadParameterAsync(new RadioParameterRequest { Parameter = "AF_GAIN" }, cancellationToken: ct);
            if (retained.Value != "128") throw new InvalidDataException("AF gain changed across the new grant.");
            await VerifyIc705ParametersAsync(cat, ct);
            await VerifyFreshIc705OwnerAsync(cat, fake, journal, recovered, ct);
            if (paths is not null)
                await NativeFt4HttpProbe.RunIc705Async(paths, pipe, suffix + "-705", ct);
            Console.WriteLine("PASS: IC-705 real UDP Device recovery, journal, parameter readback and fresh RX.");
        }
        finally
        {
            first.Cancel();
            second.Cancel();
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            try { await StopRadioAsync(radio, ct.IsCancellationRequested ? ct : second.Token); }
            finally
            {
                if (File.Exists(journal)) File.Delete(journal);
                if (Directory.Exists(timedDir)) Directory.Delete(timedDir, recursive: true);
            }
        }
    }

    private static GrpcChannel OpenIc705Channel(string pipe)
    {
        var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (_, token) =>
            {
                var stream = new NamedPipeClientStream(".", pipe, PipeDirection.InOut,
                    PipeOptions.Asynchronous, TokenImpersonationLevel.None);
                try { await stream.ConnectAsync(3000, token); return stream; }
                catch { await stream.DisposeAsync(); throw; }
            }
        };
        return GrpcChannel.ForAddress("http://localhost",
            new GrpcChannelOptions { HttpHandler = handler, DisposeHttpClient = true });
    }

    private static async Task StopRadioAsync(Task radio, CancellationToken ct)
    {
        try { await radio; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private static async Task<DeviceSnapshot> AwaitIc705Async(StationDevice.StationDeviceClient cat, CancellationToken ct)
    {
        while (true)
        {
            try
            {
                var state = await cat.ReadbackAsync(new DeviceReadbackRequest(),
                    deadline: DateTime.UtcNow.AddSeconds(5), cancellationToken: ct);
                if (state.RadioModel != "IC-705" || state.HasDualwatchEnabled ||
                    state.SupportsDuplexFrequencies || state.OperatingPath != "SIMPLEX")
                    throw new InvalidDataException("Incorrect single-receiver radio identity.");
                return state;
            }
            catch (RpcException ex) when (ex.StatusCode is StatusCode.Unavailable or StatusCode.DeadlineExceeded)
            { await Task.Delay(100, ct); }
        }
    }

    private static async Task VerifyIc705ParametersAsync(StationDevice.StationDeviceClient cat, CancellationToken ct)
    {
        foreach (var (key, value) in new[] { ("AF_GAIN", "128"), ("WLAN_MOD_LEVEL", "255"),
            ("DATA_OFF_MOD", "WLAN"), ("DATA_MOD", "WLAN"), ("FIXED_EDGE", "432000100 433000100") })
        {
            var request = new RadioParameterRequest { Parameter = key, Value = value, Range = 17, Edge = 3 };
            var written = await cat.WriteParameterAsync(request, cancellationToken: ct);
            request.Value = "";
            var read = await cat.ReadParameterAsync(request, cancellationToken: ct);
            if (written.Value != value || read.Value != value)
                throw new InvalidDataException("IC-705 Device readback mismatch: " + key);
        }
    }

    private static async Task InjectLostPttAckAsync(StationDevice.StationDeviceClient cat,
        FakeNativeIcomRadio fake, string journal, CancellationToken ct)
    {
        fake.DropNextPttOnAck();
        try
        {
            await cat.ExecuteAsync(new DeviceCommand
            {
                Operation = DeviceOperation.DeviceManualBegin, TransactionId = "lost-705-ack",
                SessionId = "retired-operator", FrequencyHz = 432_080_000, Mode = "USB-D", AudioSource = "LAN"
            }, cancellationToken: ct);
            throw new InvalidDataException("Lost PTT acknowledgement reported success.");
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.Unavailable) { }
        if (!fake.Ic705Ptt || fake.Ic705PttOnWrites != 1 || !File.Exists(journal) ||
            !File.ReadAllText(journal).Contains("lost-705-ack", StringComparison.Ordinal))
            throw new InvalidDataException("Uncertain PTT did not retain the durable owner journal.");
    }

    private static async Task VerifyFreshIc705OwnerAsync(StationDevice.StationDeviceClient cat,
        FakeNativeIcomRadio fake, string journal, DeviceSnapshot recovered, CancellationToken ct)
    {
        var command = new DeviceCommand
        {
            Operation = DeviceOperation.DeviceManualBegin, TransactionId = "fresh-705-owner",
            SessionId = "fresh-operator", FrequencyHz = 432_080_000, Mode = "USB-D", AudioSource = "LAN"
        };
        var keyed = await cat.ExecuteAsync(command, cancellationToken: ct);
        if (!keyed.ActualPtt || keyed.ActiveTransactionId != command.TransactionId ||
            keyed.TransactionEpoch <= recovered.TransactionEpoch || !File.Exists(journal))
            throw new InvalidDataException("Fresh IC-705 owner did not acquire an independent lease.");
        var staleRelease = await cat.ReleaseSessionAsync(
            new DeviceReleaseSessionRequest { SessionId = "retired-operator" }, cancellationToken: ct);
        if (!staleRelease.ActualPtt || !fake.Ic705Ptt || staleRelease.ActiveTransactionId != command.TransactionId)
            throw new InvalidDataException("Retired session released the replacement owner.");
        await NativeTxOwnershipProbe.AssertRejectedAsync(cat,
            new DeviceCommand { TransactionId = "lost-705-ack", SessionId = "retired-operator" },
            recovered.TransactionEpoch, ct);
        command.Operation = DeviceOperation.DeviceManualEnd;
        var released = await cat.ExecuteAsync(command, cancellationToken: ct);
        if (released.ActualPtt || fake.Ic705Ptt || File.Exists(journal))
            throw new InvalidDataException("Replacement lease was not released.");
    }

    private static void VerifyIc705Recovery(DeviceSnapshot recovered, DeviceSnapshot initial,
        FakeNativeIcomRadio fake, string journal)
    {
        if (recovered.ActualPtt || fake.Ic705Ptt || fake.Ic705PttOffWrites != 1 ||
            fake.Ic705PttOnWrites != 1 || File.Exists(journal) ||
            recovered.ActiveTransactionId.Length != 0 || !recovered.DigitalAutomationPaused ||
            recovered.TransactionEpoch <= initial.TransactionEpoch)
            throw new InvalidDataException("IC-705 recovery did not release the orphan before accepting commands.");
    }
}
