using Google.Protobuf;
using Grpc.Core;
using SkyRoof.Remote.Ipc;
using SkyRoof.Telemetry;
using System.Text.Json;
using System.Threading.Channels;

namespace SkyRoof.Remote.Station;

public sealed class StationArica2Service(Arica2StationRuntime runtime) : StationArica2.StationArica2Base
{
    public override Task<Arica2WorkspaceSnapshot> Read(Arica2ReadRequest request, ServerCallContext context) =>
        Task.FromResult(runtime.Read(request.HasCommandId ? request.CommandId : null));
    public override Task<Arica2WorkspaceSnapshot> Configure(Arica2MissionConfiguration request, ServerCallContext context) =>
        Task.FromResult(runtime.Configure(request));
    public override Task<Arica2WorkspaceSnapshot> NewCapture(Arica2ReadRequest request, ServerCallContext context) =>
        Task.FromResult(runtime.NewCapture());
    public override Task<Arica2WorkspaceSnapshot> Stop(Arica2ReadRequest request, ServerCallContext context) =>
        Task.FromResult(runtime.Stop());
    public override async Task<Arica2WorkspaceSnapshot> Send(Arica2SendRequest request, ServerCallContext context)
    {
        try { return await runtime.SendAsync(request, context.CancellationToken); }
        catch (ArgumentException error) { throw new RpcException(new Status(StatusCode.InvalidArgument, error.Message)); }
        catch (InvalidOperationException error) { throw new RpcException(new Status(StatusCode.FailedPrecondition, error.Message)); }
        catch (TimeoutException error) { throw new RpcException(new Status(StatusCode.DeadlineExceeded, error.Message)); }
    }
}

public sealed partial class Arica2StationRuntime : BackgroundService
{
    private readonly object sync = new();
    private readonly TrackingJobRunner tracking;
    private readonly ILogger<Arica2StationRuntime> logger;
    private readonly Arica2CaptureArchive archive;
    private readonly string configPath;
    private string capturePath;
    private Arica2CaptureSession capture = new();
    private readonly Arica2Mailbox mailbox = new();
    private readonly Queue<string> events = new();
    private Arica2MissionConfiguration config = new() { Mission = "image", Bt = 0.5, Amplitude = 0.5f, PreambleFlags = 32, TailFlags = 4 };
    private Arica2TxTransaction? transaction;
    private CancellationTokenSource? sending;
    private long kissGeneration;
    private (string Job, string Principal, DateTimeOffset Armed, DateTimeOffset End)? kissArm;
    private readonly Channel<(Arica2SendRequest Request, string Job, long Generation)> kissRequests =
        Channel.CreateBounded<(Arica2SendRequest, string, long)>(1);
    private readonly Arica2BeaconDetector beacon = new();
    private string beaconJob = "", beaconSession = "", beaconLane = "";
    private DateTimeOffset beaconWindowEnd, beaconLastTone;
    private bool dirty;
    private string detail = "";

    public Arica2StationRuntime(TrackingJobRunner tracking, ILogger<Arica2StationRuntime> logger)
    {
        this.tracking = tracking;
        this.logger = logger;
        string root = Environment.GetEnvironmentVariable("SKYROOF_ARICA2_DIRECTORY") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SkyRoof", "Remote", "ARICA-2");
        archive = new Arica2CaptureArchive(root);
        configPath = Path.Combine(root, "mission.json");
        capturePath = archive.NewPath();
        try
        {
            if (archive.List().FirstOrDefault() is string latest) { capture = archive.Read(latest); capturePath = latest; }
            if (File.Exists(configPath)) config = JsonParser.Default.Parse<Arica2MissionConfiguration>(File.ReadAllText(configPath));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidJsonException or InvalidProtocolBufferException)
        { logger.LogWarning(error, "ARICA-2 session restore failed"); }
    }

    private void AddEvent(string message)
    {
        if (events.Count >= 200) events.Dequeue();
        events.Enqueue($"{DateTimeOffset.UtcNow:HH:mm:ss}Z {message}");
    }

    private Arica2WorkspaceSnapshot Snapshot(int? command)
    {
        var result = new Arica2WorkspaceSnapshot
        {
            Configuration = config.Clone(), TxState = transaction?.State.ToString() ?? "Idle",
            BeaconWindowEndUtcMs = beaconWindowEnd > DateTimeOffset.UtcNow ? beaconWindowEnd.ToUnixTimeMilliseconds() : 0,
            Detail = detail, RecoveredIntervals = -1, ImageState = "waiting"
        };
        result.CommandIds.AddRange(capture.CommandIds);
        int? selected = command ?? (capture.CommandIds.Count == 0 ? null : capture.CommandIds[0]);
        var associated = selected is int id ? capture.Associated(id) : null;
        var progress = associated?.Progress;
        if (associated != null && progress != null && selected is int selectedId)
        {
            result.SelectedCommandId = selectedId;
            result.AssociatedCommandIds.AddRange(associated.SourceCommands);
            result.ReceivedPackets = progress.Received;
            result.Conflicts = progress.Conflicts;
            if (progress.SuggestedGroupIndex is int recommendation) result.RecommendedGroup = recommendation;
            foreach (var group in progress.Groups)
                result.Groups.Add(new Arica2PacketGroup { Index = group.Index, First = group.FirstPacketId, Last = group.LastPacketId, Received = group.Received });
            var jpeg = associated.ContiguousJpeg;
            if (jpeg != null) { result.Jpeg = ByteString.CopyFrom(jpeg); result.ImageState = "contiguous-candidate"; }
            else if (associated.Partial is { } partial)
            {
                result.Jpeg = ByteString.CopyFrom(partial.Jpeg);
                result.RecoveredIntervals = partial.RecoveredCount;
                result.ImageState = "partial";
            }
        }
        else for (int i = 0; i < 13; i++)
            result.Groups.Add(new Arica2PacketGroup { Index = i, First = i * 25 + 1, Last = (i + 1) * 25 });
        foreach (var slot in mailbox.Snapshot())
            result.Slots.Add(new Arica2SlotView { Id = slot.Id, State = slot.State.ToString(), Callsign = slot.Callsign ?? "",
                Message = slot.Message ?? "", ObservedUtcMs = slot.ObservedUtc?.ToUnixTimeMilliseconds() ?? 0 });
        result.Events.AddRange(events);
        return result;
    }

    public Arica2WorkspaceSnapshot Read(int? command)
    { lock (sync) return Snapshot(command); }

    public Arica2WorkspaceSnapshot Configure(Arica2MissionConfiguration input)
    {
        _ = Arica2Protocol.ImageRequest(input.Callsign, 0);
        if (input.Mission is not ("image" or "message") || input.StartUtcMs <= 0 || input.EndUtcMs <= input.StartUtcMs ||
            !double.IsFinite(input.Bt) || input.Bt <= 0 || !float.IsFinite(input.Amplitude) ||
            input.Amplitude is <= 0 or > 1 || input.PreambleFlags < 1 || input.TailFlags < 1 ||
            (long)input.PreambleFlags + input.TailFlags > 9000)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid ARICA-2 published mission window or modem parameters."));
        _ = DateTimeOffset.FromUnixTimeMilliseconds(input.StartUtcMs);
        _ = DateTimeOffset.FromUnixTimeMilliseconds(input.EndUtcMs);
        lock (sync)
        {
            if (sending != null) throw new RpcException(new Status(StatusCode.FailedPrecondition, "Finish the active TX first."));
            Directory.CreateDirectory(Path.GetDirectoryName(configPath) ?? throw new InvalidOperationException("Missing mission directory."));
            var replacement = input.Clone();
            string temp = configPath + ".tmp";
            File.WriteAllText(temp, JsonFormatter.Default.Format(replacement));
            File.Move(temp, configPath, true);
            transaction?.Stop();
            config = replacement;
            beaconWindowEnd = default;
            kissArm = null;
            kissGeneration++;
            AddEvent("Mission configuration updated");
            return Snapshot(null);
        }
    }

    public Arica2WorkspaceSnapshot NewCapture()
    {
        lock (sync)
        {
            if (sending != null) throw new RpcException(new Status(StatusCode.FailedPrecondition, "Finish the active TX first."));
            Checkpoint();
            var next = new Arica2CaptureSession();
            string path = archive.NewPath();
            archive.Checkpoint(path, next);
            capture = next;
            capturePath = path;
            AddEvent("New image capture");
            return Snapshot(null);
        }
    }

    public Arica2WorkspaceSnapshot Stop()
    {
        lock (sync)
        {
            transaction?.Stop();
            kissArm = null;
            kissGeneration++;
            beaconWindowEnd = default;
            sending?.Cancel();
            AddEvent("Stop requested");
            return Snapshot(null);
        }
    }

    public async Task<Arica2WorkspaceSnapshot> SendAsync(Arica2SendRequest input, CancellationToken ct, string? expectedJob = null, long? expectedKissGeneration = null)
    {
        var job = await tracking.GetStatusAsync(ct);
        if (!job.Running || job.Latest?.NoradNumber != 68796 || (expectedJob != null && job.JobId != expectedJob))
            throw new InvalidOperationException("Start ARICA-2 tracking first.");
        if (string.IsNullOrWhiteSpace(input.Principal)) throw new ArgumentException("Operator identity is required.");
        var now = DateTimeOffset.UtcNow;
        var end = DateTimeOffset.FromUnixTimeMilliseconds(input.ConfirmedWindowEndUtcMs);
        long? autoGeneration = null;
        if (input.ConfirmedWindowEndUtcMs == 0)
        {
            var observed = await WaitForBeaconAsync(job.JobId, ct);
            end = observed.End;
            autoGeneration = observed.Generation;
        }
        Arica2MissionConfiguration options;
        Arica2TxTransaction tx;
        CancellationTokenSource lifetime;
        now = DateTimeOffset.UtcNow;
        lock (sync)
        {
            if (sending != null || transaction?.State == Arica2TransactionState.AwaitingResponse)
                throw new InvalidOperationException("An ARICA-2 request is already active.");
            if (autoGeneration is long auto && (auto != kissGeneration || beaconJob != job.JobId || beaconWindowEnd != end))
                throw new InvalidOperationException("CW receive window changed while preparing the request.");
            if (expectedKissGeneration is long generation && generation != kissGeneration)
                throw new InvalidOperationException("KISS authorization was revoked.");
            options = config.Clone();
            if (input.Operation == "arm-kiss")
            {
                var start = DateTimeOffset.FromUnixTimeMilliseconds(options.StartUtcMs);
                var stop = DateTimeOffset.FromUnixTimeMilliseconds(options.EndUtcMs);
                if (now < start || now >= stop || end <= now || end > now.AddSeconds(15))
                    throw new InvalidOperationException("Mark a current receive window within the published mission first.");
                kissGeneration++;
                kissArm = (job.JobId, input.Principal, now, end < stop ? end : stop);
                detail = "One local KISS request armed";
                AddEvent(detail);
                return Snapshot(null);
            }
            kissArm = null;
            kissGeneration++;
            tx = PrepareTransaction(input, options, job.JobId, now, ref end);
            transaction = tx;
            beaconWindowEnd = default;
            lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
            sending = lifetime;
            detail = "Station waveform requested";
            AddEvent("TX " + input.Operation + " requested");
        }
        try
        {
            var receipt = await tracking.SendArica2WaveformAsync(job.JobId, tx.Payload(), options, end, input.Principal, lifetime.Token);
            lock (sync)
            {
                if (receipt.State is not ("completed" or "queued-unverified")) tx.MarkFailed(receipt.State);
                else tx.MarkTransmitted(DateTimeOffset.UtcNow, TimeSpan.FromSeconds(15));
                detail = receipt.State + " / " + receipt.PlaybackBackend;
                AddEvent("TX " + detail);
                return Snapshot(null);
            }
        }
        catch (Exception error)
        {
            lock (sync)
            {
                // A cancelled RPC alone is not proof of physical PTT release.
                if (tx.State == Arica2TransactionState.Transmitting) tx.MarkFailed(error.Message);
                detail = "TX interrupted; inspect Device PTT status: " + error.Message;
                AddEvent(detail);
                return Snapshot(null);
            }
        }
        finally
        {
            lock (sync) { sending = null; lifetime.Dispose(); }
        }
    }

    private static Arica2TxTransaction PrepareTransaction(Arica2SendRequest input,
        Arica2MissionConfiguration options, string jobId, DateTimeOffset now, ref DateTimeOffset end)
    {
        var mode = options.Mission == "image" ? Arica2MissionMode.Image : Arica2MissionMode.Message;
        Arica2TxRequest request = input.Operation switch
        {
            "image" => new(jobId, options.Callsign, Arica2MissionMode.Image, GroupIndex: input.GroupIndex),
            "download" => new(jobId, options.Callsign, Arica2MissionMode.Message, MessageType: Arica2MessageType.Download, Slot: input.Slot),
            "upload" => new Arica2TxRequest(jobId, options.Callsign, Arica2MissionMode.Message, MessageType: Arica2MessageType.Upload) { Message = input.Message },
            "confirm" => new(jobId, options.Callsign, Arica2MissionMode.Message, MessageType: Arica2MessageType.Confirm),
            "parrot" => new Arica2TxRequest(jobId, options.Callsign, Arica2MissionMode.Message, MessageType: Arica2MessageType.Parrot) { Message = input.Message },
            _ => throw new ArgumentException("Unknown ARICA-2 operation.")
        };
        var tx = new Arica2TxTransaction(request);
        var mission = new Arica2MissionWindow(jobId, mode, DateTimeOffset.FromUnixTimeMilliseconds(options.StartUtcMs),
            DateTimeOffset.FromUnixTimeMilliseconds(options.EndUtcMs));
        if (end > mission.EndUtc) end = mission.EndUtc;
        if (end > now.AddSeconds(15))
            throw new ArgumentException("Message receive window cannot exceed 15 seconds from the observed beacon end.");
        var duration = TimeSpan.FromSeconds(4 + Arica2G3ruh.Encode(tx.Payload(), options.PreambleFlags, options.TailFlags).Length / 4800d);
        if (!tx.TryBegin(jobId, mission, now, duration, end, true))
            throw new InvalidOperationException("No valid published mission/observed receive window for this request.");
        return tx;
    }

    private void Checkpoint()
    {
        if (!dirty) return;
        archive.Checkpoint(capturePath, capture);
        dirty = false;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.WhenAll(ReceiveAsync(stoppingToken), TickAsync(stoppingToken), KissLoopAsync(stoppingToken), BeaconLoopAsync(stoppingToken)); }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            lock (sync)
            {
                sending?.Cancel();
                try { Checkpoint(); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                { logger.LogWarning(error, "ARICA-2 capture checkpoint failed"); }
            }
        }
    }

    private async Task TickAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(token))
        {
            lock (sync)
            {
                var before = transaction?.State;
                transaction?.Tick(DateTimeOffset.UtcNow);
                if (transaction is { } active && before != active.State) AddEvent("TX " + active.State);
                try { Checkpoint(); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                { logger.LogWarning(error, "ARICA-2 capture checkpoint failed"); }
            }
        }
    }

}
