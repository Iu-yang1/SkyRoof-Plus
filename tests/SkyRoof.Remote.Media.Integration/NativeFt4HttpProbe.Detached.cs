using Grpc.Net.Client;
using SkyRoof.Remote.Ipc;

internal static partial class NativeFt4HttpProbe
{
    private static GrpcChannel StationChannel(string pipe)
    {
        var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (_, token) =>
            {
                var stream = LocalPipeClient.Create(pipe);
                try { await stream.ConnectAsync(5000, token); return stream; }
                catch { await stream.DisposeAsync(); throw; }
            }
        };
        return GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions { HttpHandler = handler });
    }

    private static async Task VerifyDetachedFt4Async(string stationPipe, string dspPipe, FakeNativeIcomRadio radio, CancellationToken ct)
    {
        byte[] expected = await ReadWaveformAsync(dspPipe, ct, AutoMessages[0]);
        radio.BeginWaveformCapture();
        string id;
        using (var first = StationChannel(stationPipe))
        {
            var started = await new StationAutoQso.StationAutoQsoClient(first).StartAsync(new AutoQsoStart
            {
                Owner = "local-fixture", Mode = "FT4", Call = "K1ABC", Grid = "FN42",
                Target = "W1XYZ", Attempts = 3, FrequencyHz = 435_550_000,
                AudioHz = 1500, Gain = 0.5f, Odd = false, Detached = true
            }, deadline: DateTime.UtcNow.AddSeconds(10), cancellationToken: ct);
            id = started.JobId;
        }
        // Close the initiating IPC channel before the scheduled transmission.
        // A new observer must see the same durable job, not start another one.
        using var second = StationChannel(stationPipe);
        var client = new StationAutoQso.StationAutoQsoClient(second);
        var query = new AutoQsoQuery { JobId = id, Owner = "local-fixture" };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            while (true)
            {
                var page = await client.EventsAsync(query, cancellationToken: timeout.Token);
                if (page.Status.JobId != id || !page.Status.Detached)
                    throw new InvalidDataException("Detached job was not restored to a new observer.");
                foreach (var item in page.Events)
                {
                    query.AfterSequence = item.Sequence;
                    if (item.State == "sent")
                    {
                        VerifyAutoPcm(radio.EndWaveformCapture(), expected);
                        Console.WriteLine("PASS: Station detached FT4 survived initiating channel disposal; reconnected observer received exact waveform receipt.");
                        return;
                    }
                }
                if (!page.Status.Running) throw new InvalidDataException("Detached FT4 ended before first TX: " + page.Status.State);
                await Task.Delay(50, timeout.Token);
            }
        }
        finally
        {
            var stopped = await client.StopAsync(query, deadline: DateTime.UtcNow.AddSeconds(10));
            if (stopped.Running) throw new InvalidDataException("Detached automatic QSO did not stop.");
            query.AfterSequence = 0;
            var history = await client.EventsAsync(query, deadline: DateTime.UtcNow.AddSeconds(5));
            if (history.Events.Count == 0 || history.Events[^1].State is not ("cancelled" or "error" or "completed" or "attempts-exhausted"))
                throw new InvalidDataException("Detached job terminal history unavailable.");
        }
    }
}
