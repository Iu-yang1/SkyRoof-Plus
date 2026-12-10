using System.Security.Cryptography;
using Grpc.Core;
using SkyRoof.Remote.Foundation.Timing;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Device;

public sealed partial class StationDeviceService
{
    private string? _timedTransaction;
    private readonly TimedTxProgressRegistry waveformProgress = new();

    public override Task<TimedTxProgress> ReadTimedTxProgress(TimedTxProgressRequest request, ServerCallContext context) =>
        Task.FromResult(waveformProgress.Read(request));
    // Start the acknowledged key transaction earlier; the RF waveform still starts at the exact UTC deadline.
    private static readonly TimeSpan KeyLead = TimeSpan.FromMilliseconds(1500);
    // CAT frequency/mode/LAN configuration can require multiple acknowledged transactions.
    private static readonly TimeSpan PreparationLead = TimeSpan.FromMilliseconds(2500);
    // FT4 reply windows can leave less than the preferred lead. Arm early when possible,
    // but do not reject a valid short-window reply solely because the preferred lead is unavailable.
    private static readonly TimeSpan MinimumArmLead = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Tail = TimeSpan.FromMilliseconds(100);
    private const long MaxLatenessNs = 80_000_000;

    public override async Task<TimedTxReceipt> RunTimedTx(TimedTxRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        PreparedTimedTx? prepared = null;
        TimedTxReceipt? receipt = null;
        string final = "failed";
        Guid? progressId = null;
        try
        {
            if (request.StartWhenReady) progressId = waveformProgress.Begin(request);
            if (request.StartWhenReady && LocalWaveformPlayback.Configured)
                return await RunLocalWaveformAsync(request, LocalWaveformPlayback.Prepare, ct);
            prepared = await PrepareTimedTxAsync(request, ct);
            receipt = await ExecuteTimedTxAsync(prepared, ct);
            final = receipt.State;
            return receipt;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            final = "cancelled";
            throw;
        }
        catch (ArgumentException e) { throw new RpcException(new Status(StatusCode.InvalidArgument, e.Message)); }
        catch (InvalidOperationException e) { throw new RpcException(new Status(StatusCode.FailedPrecondition, e.Message)); }
        catch (TimeoutException e)
        { throw new RpcException(new Status(StatusCode.DeadlineExceeded, e.Message)); }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or NAudio.MmException or System.Runtime.InteropServices.COMException)
        { throw FailedCat(e); }
        finally
        {
            try
            {
                if (prepared is not null)
                    TimedTxHistory.Finish(prepared.Job.Id, final, receipt, logger);
            }
            finally { if (progressId is Guid id) waveformProgress.End(id); }
        }
    }

    private async Task<PreparedTimedTx> PrepareTimedTxAsync(TimedTxRequest request, CancellationToken ct)
    {
        var (id, bytes, hash) = ReadTimedWaveform(request);
        var scheduler = new TimedTxScheduler();
        TimedTxJob? job = request.StartWhenReady ? null : ArmWaveform(request, scheduler, id, bytes.Length / 2, hash);
        var native = cat as NativeIcomCatBackend;
        var audio = native?.Tx ?? throw new InvalidOperationException("Timed TX requires an active native TX Audio Grant.");
        var waveform = audio.PrepareWaveform(bytes);
        await SealOnceAsync(id, bytes, ct);
        job ??= ArmWaveform(request, scheduler, id, bytes.Length / 2, hash);
        var command = new DeviceCommand { Operation = DeviceOperation.DeviceDigitalBegin,
            TransactionId = id.ToString("N"), SessionId = request.SessionId,
            FrequencyHz = request.FrequencyHz, Mode = request.Mode, AudioSource = "LAN",
            RestoreRxFrequencyHz = request.RestoreRxFrequencyHz };
        return new(job, scheduler, command, audio, waveform);
    }

    private static (Guid Id, byte[] Pcm, string Hash) ReadTimedWaveform(TimedTxRequest request)
    {
        if (!Guid.TryParse(request.JobId, out Guid id) || id == Guid.Empty ||
            string.IsNullOrWhiteSpace(request.SessionId) || string.IsNullOrWhiteSpace(request.AuthorizedPrincipal) ||
            request.FrequencyHz <= 0 || string.IsNullOrWhiteSpace(request.Mode) ||
            request.Pcm16.Length < 2 || request.Pcm16.Length % 2 != 0 ||
            (request.StartWhenReady && request.TargetUtcNanoseconds != 0))
            throw new ArgumentException("Invalid timed TX metadata or PCM.");
        byte[] bytes = request.Pcm16.ToByteArray();
        string hash = Convert.ToHexString(SHA256.HashData(bytes));
        if (!hash.Equals(request.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Timed TX SHA-256 mismatch.");
        return (id, bytes, hash);
    }

    private static TimedTxJob ArmWaveform(TimedTxRequest request, TimedTxScheduler scheduler,
        Guid id, int samples, string hash)
    {
        var clock = StationMonotonicClock.Capture();
        long target = request.StartWhenReady ? clock.UtcNanoseconds + 3_000_000_000L : request.TargetUtcNanoseconds;
        scheduler.Seal(id, request.AuthorizedPrincipal, target, 48000, samples, hash);
        return scheduler.Arm(id, clock, StationMonotonicClock.Now,
            MinimumArmLead.Ticks * 100);
    }

    private async Task SealOnceAsync(Guid id, byte[] pcm, CancellationToken ct)
    {
        string root = TimedTxHistory.Root;
        Directory.CreateDirectory(root);
        // Durable single-use claim: never automatically replay a possibly keyed job.
        await using (var claim = new FileStream(Path.Combine(root, id.ToString("N") + ".claim"),
            FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            await claim.WriteAsync(id.ToByteArray(), ct);
            claim.Flush(flushToDisk: true);
        }
        try
        {
            var store = new TimedWaveformStore(root);
            using var input = new MemoryStream(pcm, writable: false);
            await store.UploadAndSealAsync(new(id, 48000, 1, TimedWaveformFormat.Pcm16Le, pcm.Length / 2), input, ct);
            if (!await store.VerifyAsync(id, ct)) throw new InvalidDataException("Sealed timed waveform verification failed.");
        }
        catch
        {
            TimedTxHistory.Finish(id, ct.IsCancellationRequested ? "cancelled" : "seal-failed", null, logger);
            throw;
        }
    }

    private sealed record PreparedTimedTx(TimedTxJob Job, TimedTxScheduler Scheduler,
        DeviceCommand Command, NativeIcomTxAudio Audio, TimedNativeWaveform Waveform);
}
