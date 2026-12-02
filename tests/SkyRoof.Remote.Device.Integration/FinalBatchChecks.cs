using System.Net;
using System.Net.Sockets;
using System.Text;
using SkyRoof.NativeRotator;
using SkyRoof.Remote.Device;

internal static class FinalBatchChecks
{
    internal static async Task RunAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await HamlibAsync(deadline.Token);
        await MotorAsync(deadline.Token);
        var calibration = new Rc3040sCalibration(2.5, -1.25);
        var wire = calibration.ToWire(90, 30, 2.5, 450, 0, 178.75);
        Check(wire.Azimuth == 88 && wire.Elevation == 31, "Calibrated inverse pointing");
        var physical = calibration.ToPhysical(wire);
        Check(physical.Azimuth == 90.5 && physical.Elevation == 29.75, "Calibrated feedback");
        var boundary = calibration.ToWire(450, 0, 2.5, 450, 0, 178.75);
        Check(boundary.Azimuth == 447 && boundary.Elevation == 2, "Quantized travel bounds");
        Check(Rc3040sManagementService.TryParse(
            "RC_3040S_67S_8H_260223_C 1234567890ABCD\nNET SETUP\nAT+AZ_SPD=01000\nAT+EL_SPD=02000\n",
            1, false, out var snapshot) && snapshot.AzRaw == 1000 && snapshot.ElRaw == 2000 &&
            snapshot.DeviceIdSuffix == "ABCD", "RC-3040S management snapshot");
        Console.WriteLine("PASS: Hamlib split and native motor/management fixtures.");
    }

    private static async Task HamlibAsync(CancellationToken token)
    {
        await using var rig = new FakeRigctld();
        await using var link = new RigctldLink("127.0.0.1", rig.Port);
        var cat = new RadioCatBackend(link, CatDialect.RigctldSplit);
        Check(await cat.AccessHamlibParameterAsync("HAMLIB_LEVEL:READABLE", null, token) == "RF RFPOWER AGC",
            "Driver-specific Hamlib capability list");
        Check(await cat.AccessHamlibParameterAsync("HAMLIB_LEVEL:RFPOWER", "0.25", token) == "0.25" &&
            rig.Count("L RFPOWER 0.25") == 1, "Hamlib level write and readback");
        Check(await cat.ReadTxFrequencyAsync(token) == 435650000 && cat.SupportsDuplexFrequencies,
            "Hamlib split readback");
        await cat.SetTxFrequencyAsync(435550000, token);
        await cat.SetTxModeAsync("LSB", token);
        Check(await cat.ReadRxFrequencyAsync(token) == 145900000 &&
            rig.Count("I 435550000") == 1 && rig.Count("X LSB 0") == 1, "Independent split TX");
        rig.SetSplit(false);
        try
        {
            await cat.SetTxFrequencyAsync(435500000, token);
            throw new InvalidOperationException("Unexpected RX write after split disabled.");
        }
        catch (IOException error) when (error.Message.Contains("Split was disabled", StringComparison.Ordinal)) { }
        Check(rig.Count("F 435500000") == 0, "No RX write after split transition");
        Check(await cat.ReadTxFrequencyAsync(token) == 145900000 && !cat.SupportsDuplexFrequencies,
            "Hamlib simplex readback");
    }

    private static async Task MotorAsync(CancellationToken token)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var c2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var serve = ServeMotorAsync(listener, c2, token);
            await using var motor = new Rc3040sMotorLink("127.0.0.1", port);
            await motor.PointAsync(90, 30, () => true, token);
            var read = motor.ReadAsync(token);
            await c2.Task.WaitAsync(token);
            await motor.StopAsync(token);
            var position = await read;
            Check(position.Azimuth == 90 && position.Elevation == 30, "Native motor readback");
            await serve;
        }
        finally { listener.Stop(); }
    }

    private static async Task ServeMotorAsync(TcpListener listener, TaskCompletionSource c2, CancellationToken token)
    {
        using var client = await listener.AcceptTcpClientAsync(token);
        using var stream = client.GetStream();
        Check(await ReadCommandAsync(stream, token) == "W090 030", "Native point wire");
        Check(await ReadCommandAsync(stream, token) == "C2", "Native C2 wire");
        c2.SetResult();
        Check(await ReadCommandAsync(stream, token) == "S", "STOP before outstanding C2 reply");
        await stream.WriteAsync(Encoding.ASCII.GetBytes("AZ=090 EL=030\r"), token);
    }

    private static async Task<string> ReadCommandAsync(Stream stream, CancellationToken token)
    {
        var bytes = new List<byte>();
        var one = new byte[1];
        while (await stream.ReadAsync(one, token) != 0)
        {
            if (one[0] == 13) return Encoding.ASCII.GetString(bytes.ToArray());
            bytes.Add(one[0]);
        }
        throw new IOException("Unexpected motor command EOF.");
    }

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }
}
