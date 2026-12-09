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
    bool Conjugate = false, long FirstSample = 0, long? EndSample = null, double PreRollSeconds = 2, int BlockSamples = 4096,
    IReadOnlyList<ReplayFrequencyPoint>? FrequencyTrack = null);

internal sealed record ReplayOutput(Action<ReplayFrame> Frame, Action<ReplayProduct> Product,
    Action<long, long>? Progress = null, Action? Complete = null);

/// <summary>Frozen replay configuration; no live receiver or radio is used.</summary>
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
        DecodeCoreAsync(reader, new(offsetHz, FirstSample: reader.Position), new(frame, product, progress),
            beforeBlock is null ? null : (_, token) => beforeBlock(token), cancellationToken);

    public async Task RunAsync(ReplayIqReader reader, ReplayDecodeOptions options, ReplayRunControl control,
        ReplayOutput output, CancellationToken cancellationToken = default)
    {
        control.Start();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(control.Token, cancellationToken);
        try
        {
            await Task.Run(() => DecodeCoreAsync(reader, options, output, control.WaitAsync, linked.Token),
                linked.Token).ConfigureAwait(false);
            do
            {
                await control.WaitAsync(0, linked.Token).ConfigureAwait(false);
                linked.Token.ThrowIfCancellationRequested();
            } while (!control.TryBeginFinalize());
            output.Complete?.Invoke();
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
        using var archive = new TelemetryReplayArchive(archiveRoot, ResolveIdentity(reader), _profile, options,
            reader.Format.SampleRate, reader.Metadata);
        await RunAsync(reader, options, control, new(archive.AcceptFrame, archive.AcceptProduct, progress, archive.Complete),
            cancellationToken).ConfigureAwait(false);
        return archive.DirectoryPath;
    }

    private ReplayIdentity ResolveIdentity(ReplayIqReader reader) =>
        _identity.RecordingStartUtc.HasValue ? _identity :
        _identity with { RecordingStartUtc = reader.Metadata.StartUtc };

    private async Task DecodeCoreAsync(ReplayIqReader reader, ReplayDecodeOptions options,
        ReplayOutput output, Func<double, CancellationToken, Task>? beforeBlock, CancellationToken token)
    {
        using var decoder = new ReplayDecodeWorker(reader, options, ResolveIdentity(reader), _profile, output);
        await decoder.ProcessAsync(beforeBlock, token).ConfigureAwait(false);
    }
}
