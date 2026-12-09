using System.Runtime.InteropServices;
using System.Runtime.ExceptionServices;
using MathNet.Numerics;
using SkyRoof.Remote.Foundation.Signals;
using SkyRoof.Remote.Ipc;
using VE3NEA.SkyTlm.Core;

namespace SkyRoof.Remote.Dsp;

internal sealed record ReplayIdentity(Guid SessionId, Guid RecordingId, Guid AttemptId,
    int NoradId, DateTimeOffset? RecordingStartUtc)
{
    public string SourceKind => "OfflineReplay";
}

internal sealed record ReplayFrame(ReplayIdentity Identity, Frame Frame, bool InnerTransport,
    long SamplesConsumed, DateTimeOffset DecodedUtc, double? RecordingSeconds = null);

internal sealed record ReplayProduct(ReplayIdentity Identity, TelemetryMediaProduct Product,
    long SamplesConsumed, DateTimeOffset DecodedUtc, double? RecordingStartSeconds = null,
    bool MayIncludePreRoll = false);

internal sealed record ReplayDecodeOptions(double OffsetHz = 0, double? BandwidthHz = null,
    bool Conjugate = false, long FirstSample = 0, long? EndSample = null, double PreRollSeconds = 2, int BlockSamples = 4096);

/// <summary>Single attempt; caller owns reader, scheduling, and result persistence.
/// No live receiver, KISS server, radio, or live result bus is used.</summary>
internal sealed class TelemetryReplaySession
{
    private readonly TelemetryRxConfiguration _profile;
    private readonly ReplayIdentity _identity;

    public TelemetryReplaySession(TelemetryRxConfiguration profile, ReplayIdentity identity)
    {
        if (profile.NoradId != identity.NoradId) throw new ArgumentException("Replay satellite identity mismatch.");
        _profile = profile.Clone();
        _profile.Input = "iq-cf32";
        _profile.KissPort = 0;
        _profile.UploadSatnogs = false;
        _identity = identity;
    }

    public Task DecodeAsync(ReplayIqReader reader, double offsetHz,
        Action<ReplayFrame> frame, Action<ReplayProduct> product,
        Func<CancellationToken, Task>? beforeBlock = null, Action<long, long>? progress = null,
        CancellationToken cancellationToken = default) =>
        DecodeCoreAsync(reader, new(offsetHz, FirstSample: reader.Position), frame, product,
            beforeBlock is null ? null : (_, token) => beforeBlock(token), progress, cancellationToken);

    public async Task RunAsync(ReplayIqReader reader, ReplayDecodeOptions options, ReplayRunControl control,
        Action<ReplayFrame> frame, Action<ReplayProduct> product, Action<long, long>? progress = null,
        CancellationToken cancellationToken = default, Action? complete = null)
    {
        control.Start();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(control.Token, cancellationToken);
        try
        {
            await Task.Run(() => DecodeCoreAsync(reader, options, frame, product, control.WaitAsync,
                progress, linked.Token), linked.Token).ConfigureAwait(false);
            // A pause issued during the last Flush still needs to be honoured.
            do
            {
                await control.WaitAsync(0, linked.Token).ConfigureAwait(false);
                linked.Token.ThrowIfCancellationRequested();
            } while (!control.TryBeginFinalize());
            complete?.Invoke();
            control.Finish(ReplayRunState.Completed);
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested || control.State == ReplayRunState.Cancelling)
        {
            control.Finish(ReplayRunState.Cancelled);
            throw;
        }
        catch
        {
            control.Finish(ReplayRunState.Failed);
            throw;
        }
    }

    public async Task<string> RunArchivedAsync(ReplayIqReader reader, ReplayDecodeOptions options,
        ReplayRunControl control, string archiveRoot, Action<long, long>? progress = null,
        CancellationToken cancellationToken = default)
    {
        using var archive = new TelemetryReplayArchive(archiveRoot, ResolveIdentity(reader), _profile, options, reader.Format.SampleRate, reader.Metadata);
        await RunAsync(reader, options, control, archive.AcceptFrame, archive.AcceptProduct,
            progress, cancellationToken, archive.Complete).ConfigureAwait(false);
        return archive.DirectoryPath;
    }

    private ReplayIdentity ResolveIdentity(ReplayIqReader reader) =>
        _identity.RecordingStartUtc.HasValue ? _identity :
        _identity with { RecordingStartUtc = reader.Metadata.StartUtc };

    private async Task DecodeCoreAsync(ReplayIqReader reader, ReplayDecodeOptions options,
        Action<ReplayFrame> frame, Action<ReplayProduct> product,
        Func<double, CancellationToken, Task>? beforeBlock, Action<long, long>? progress, CancellationToken token)
    {
        var identity = ResolveIdentity(reader);
        int rate = reader.Format.SampleRate;
        long first = options.FirstSample, end = options.EndSample ?? reader.SampleCount;
        if (first < 0 || end <= first || end > reader.SampleCount ||
            !double.IsFinite(options.PreRollSeconds) || options.PreRollSeconds < 0 || options.BlockSamples is < 1 or > 4096)
            throw new ArgumentException("Invalid replay sample range.");
        if (!double.IsFinite(options.OffsetHz)) throw new ArgumentException("Invalid offset.");
        double bandwidth = options.BandwidthHz ?? Math.Min(36000,
            0.8 * (rate - 2 * Math.Abs(options.OffsetHz)));
        var channelizer = rate == IqChannelizer.OutputRate && options.OffsetHz == 0 && options.BandwidthHz is null
            ? null : new IqChannelizer(rate, options.OffsetHz, bandwidth);
        long origin = first - (long)Math.Min(first, options.PreRollSeconds * rate);
        reader.Seek(origin);
        long consumed = origin;
        bool publish = true;
        ExceptionDispatchInfo? outputFailure = null;
        // SkyTlm catches exceptions thrown by burst event handlers. Capture sink
        // failures here and rethrow outside its processing call.
        void Emit(Action action)
        {
            if (outputFailure is not null) return;
            try { action(); }
            catch (Exception error) { outputFailure = ExceptionDispatchInfo.Capture(error); }
        }
        double delay = channelizer?.GroupDelaySeconds ?? 0;
        using var modem = new TelemetryModem(_profile,
            (value, inner) =>
            {
                if (!publish) return;
                double? position = double.IsFinite(value.TimeSeconds) && value.TimeSeconds >= 0
                    ? origin / (double)rate + value.TimeSeconds - delay : null;
                // Decoder-relative timing is not guaranteed to denote the frame start.
                if (position is double seconds && ((first > 0 && seconds < first / (double)rate) || seconds >= end / (double)rate)) return;
                if (position is < 0) position = null;
                if (position is null && consumed <= first) return;
                Emit(() => frame(new(identity, value, inner, consumed, DateTimeOffset.UtcNow, position)));
            },
            value =>
            {
                if (!publish || consumed <= first) return;
                double? start = value.StartSeconds is double time && double.IsFinite(time)
                    ? Math.Max(0, origin / (double)rate + time - delay) : null;
                // Media assembly can depend on pre-roll; do not misrepresent
                // a product's completion coordinate as its capture start.
                bool usesContext = origin < first && (start is null || start < first / (double)rate);
                Emit(() => product(new(identity, value, consumed, DateTimeOffset.UtcNow, start, usesContext)));
            }, offlineReplay: true);
        var input = new float[options.BlockSamples * 2];
        try
        {
            while (reader.Position < end)
            {
                token.ThrowIfCancellationRequested();
                if (beforeBlock is not null)
                    await beforeBlock(Math.Max(0, reader.Position - first) / (double)rate, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                long boundary = reader.Position < first ? first : end;
                int length = (int)Math.Min(input.Length / 2, boundary - reader.Position);
                int count = Read(reader, input, length);
                if (count == 0) throw new EndOfStreamException("Recording ended before selected sample range.");
                consumed = reader.Position;
                Push(modem, channelizer, input, count, options.Conjugate);
                outputFailure?.Throw();
                progress?.Invoke(Math.Max(first, consumed), end);
            }
            if (beforeBlock is not null)
                await beforeBlock((end - first) / (double)rate, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            // Drain FIR group delay without advancing the recording coordinate.
            if (channelizer is not null && end > origin)
            {
                Array.Clear(input);
                long padding = (long)Math.Ceiling(channelizer.GroupDelaySeconds * rate);
                while (padding > 0)
                {
                    token.ThrowIfCancellationRequested();
                    int count = (int)Math.Min(input.Length / 2, padding);
                    Push(modem, channelizer, input, count, options.Conjugate);
                    outputFailure?.Throw();
                    padding -= count;
                }
            }
            modem.Flush();
            outputFailure?.Throw();
        }
        finally { publish = false; }
    }

    private static int Read(ReplayIqReader reader, float[] buffer, int count) =>
        reader.Read(buffer.AsSpan(0, count * 2));

    private static void Push(TelemetryModem modem, IqChannelizer? channelizer, float[] input, int count, bool conjugate)
    {
        var samples = input.AsSpan(0, count * 2);
        if (conjugate)
            for (int i = 1; i < samples.Length; i += 2) samples[i] = -samples[i];
        ReadOnlySpan<float> output = channelizer is null ? samples : channelizer.Process(samples);
        modem.PushIq(MemoryMarshal.Cast<float, Complex32>(output));
    }
}
