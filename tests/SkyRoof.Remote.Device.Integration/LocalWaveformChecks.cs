using System.Security.Cryptography;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.Extensions.Logging.Abstractions;
using SkyRoof.Remote.Device;
using SkyRoof.Remote.Ipc;

internal static class LocalWaveformChecks
{
    internal static async Task RunAsync()
    {
        VerifyProgressRegistry();
        string root = Path.Combine(Path.GetTempPath(), "skyroof-local-tx-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        const string variable = "SKYROOF_TIMED_TX_DIRECTORY";
        string? previous = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable, root);
        try
        {
            await using var rig = new FakeRigctld();
            await using var link = new RigctldLink("127.0.0.1", rig.Port);
            var cat = new RadioCatBackend(link, CatDialect.SkyCat);
            var journal = new PttLeaseJournal(Path.Combine(root, "ptt.json"), "local-waveform-check");
            var service = new StationDeviceService(cat, journal, NullLogger<StationDeviceService>.Instance);
            await VerifyCompletedAsync(service, rig, journal);
            await VerifyCancelledAsync(service, rig, journal);
            Console.WriteLine("Station local waveform completion and cancellation passed.");
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
            Directory.Delete(root, true);
        }
    }

    private static async Task VerifyCompletedAsync(StationDeviceService service, FakeRigctld rig, PttLeaseJournal journal)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var output = new TestPlayback();
        var request = Request();
        var sending = service.RunLocalWaveformAsync(request, _ => output, timeout.Token);
        await output.Started.Task.WaitAsync(timeout.Token);
        Check(journal.Exists && rig.Count("T 1") == 1, "PTT before local audio");
        output.Finished.TrySetResult();
        var receipt = await sending;
        Check(receipt.State == "completed" && receipt.PlaybackBackend == "station-wasapi" &&
            receipt.SourceSamples == 4800 && receipt.PlaybackStartedUtcNanoseconds > 0,
            "Local waveform receipt");
        Check(!journal.Exists && rig.Count("T 0") == 1, "PTT released after playback");
    }

    private static async Task VerifyCancelledAsync(StationDeviceService service, FakeRigctld rig, PttLeaseJournal journal)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var output = new TestPlayback();
        var sending = service.RunLocalWaveformAsync(Request(), _ => output, timeout.Token);
        await output.Started.Task.WaitAsync(timeout.Token);
        timeout.Cancel();
        try { await sending; throw new InvalidOperationException("Cancellation was ignored."); }
        catch (OperationCanceledException) { }
        Check(output.Stopped && !journal.Exists && rig.Count("T 0") == 2, "Cancellation stops audio and releases PTT");
    }

    private static void VerifyProgressRegistry()
    {
        var registry = new TimedTxProgressRegistry();
        var request = Request();
        var id = registry.Begin(request);
        var query = new TimedTxProgressRequest { JobId = request.JobId, AuthorizedPrincipal = request.AuthorizedPrincipal };
        var initial = registry.Read(query);
        Check(initial.State == "preparing" && initial.SourceSamples == 4800 && initial.ProcessedSourceSamples == 0, "initial waveform progress");
        registry.Report(id, "station-wasapi", 2400);
        var current = registry.Read(query);
        Check(current.State == "playing" && current.ProcessedSourceSamples == 2400 && current.PlaybackBackend == "station-wasapi", "rendered waveform progress");
        ExpectNotFound(registry, new() { JobId = request.JobId, AuthorizedPrincipal = "different-principal" });
        registry.Report(id, "station-wasapi", 5000);
        Check(registry.Read(query).ProcessedSourceSamples == 4800, "bounded sample count");
        registry.End(id);
        ExpectNotFound(registry, query);
    }

    private static void ExpectNotFound(TimedTxProgressRegistry registry, TimedTxProgressRequest query)
    {
        try { registry.Read(query); throw new InvalidOperationException("Unexpected waveform visibility."); }
        catch (RpcException error) when (error.StatusCode == StatusCode.NotFound) { }
    }

    private static TimedTxRequest Request()
    {
        byte[] pcm = new byte[9600];
        return new TimedTxRequest
        {
            JobId = Guid.NewGuid().ToString("N"), SessionId = "local-test",
            AuthorizedPrincipal = "local-test", FrequencyHz = 435650000,
            Mode = "USB", StartWhenReady = true, Pcm16 = ByteString.CopyFrom(pcm),
            Sha256 = Convert.ToHexString(SHA256.HashData(pcm))
        };
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
    }

    private sealed class TestPlayback : ILocalWaveformPlayback
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Stopped { get; private set; }
        public Task Completion => Finished.Task;
        public long RenderedSourceSamples => Finished.Task.IsCompletedSuccessfully ? 4800 : 0;
        public void Start() => Started.TrySetResult();
        public void Stop() { Stopped = true; Finished.TrySetCanceled(); }
        public void Dispose() => Stop();
    }
}
