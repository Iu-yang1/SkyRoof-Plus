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
    long SamplesConsumed, DateTimeOffset DecodedUtc, double? RecordingSeconds = null, string? RecoverySource = null);

internal sealed record ReplayProduct(ReplayIdentity Identity, TelemetryMediaProduct Product,
    long SamplesConsumed, DateTimeOffset DecodedUtc, double? RecordingStartSeconds = null,
    bool MayIncludePreRoll = false);

internal sealed record ReplayDecodeOptions(double OffsetHz = 0, double? BandwidthHz = null,
    bool Conjugate = false, long FirstSample = 0, long? EndSample = null, double PreRollSeconds = 2, int BlockSamples = 4096,
    IReadOnlyList<ReplayFrequencyPoint>? FrequencyTrack = null, double AfcSearchHz = 0,
    double AfcMinPeakDb = 8, ReplayAfcResult? AfcReport = null, bool AutoTune = false,
    ReplayAutoTuneResult? AutoTuneReport = null, IReadOnlyList<ReplayCandidateScore>? CandidateScores = null);

internal sealed record ReplayArchiveCallbacks(Action<long, long>? Progress = null,
    Action<ReplayDecodeOptions>? Resolved = null, Action<string>? AcquisitionDetail = null);

internal sealed record ReplayOutput(Action<ReplayFrame> Frame, Action<ReplayProduct> Product,
    Action<long, long>? Progress = null, Action? Complete = null, Action<ReplaySpectrumRow>? Spectrum = null, Action<ReplaySoftBurst>? SoftBurst = null);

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

    public Task DecodeAsync(IReplayIqSource reader, double offsetHz,
        Action<ReplayFrame> frame, Action<ReplayProduct> product,
        Func<CancellationToken, Task>? beforeBlock = null, Action<long, long>? progress = null,
        CancellationToken cancellationToken = default) =>
        DecodeCoreAsync(reader, new(offsetHz, FirstSample: reader.Position), new(frame, product, progress),
            beforeBlock is null ? null : (_, token) => beforeBlock(token), cancellationToken);

    public async Task RunAsync(IReplayIqSource reader, ReplayDecodeOptions options, ReplayRunControl control,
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

    public async Task<string> RunArchivedAsync(IReplayIqSource reader, ReplayDecodeOptions options,
        ReplayRunControl control, string archiveRoot, ReplayArchiveCallbacks? callbacks = null,
        CancellationToken cancellationToken = default)
    {
        var supplemental = new List<ReplayFrame>();
        if (options.AfcSearchHz > 0 || options.AutoTune)
        {
            using var acquisition = CancellationTokenSource.CreateLinkedTokenSource(control.Token, cancellationToken);
            options = await Task.Run(() => AcquireAsync(reader, options, supplemental, acquisition.Token, callbacks?.AcquisitionDetail), acquisition.Token).ConfigureAwait(false);
        }
        control.Token.ThrowIfCancellationRequested();
        cancellationToken.ThrowIfCancellationRequested();
        callbacks?.Resolved?.Invoke(options);
        var eligible = supplemental.Where(f => f.RecordingSeconds is double t && t >= options.FirstSample / (double)reader.Format.SampleRate && t < (options.EndSample ?? reader.SampleCount) / (double)reader.Format.SampleRate);
        using var archive = new TelemetryReplayArchive(archiveRoot, ResolveIdentity(reader), _profile, options,
            reader.Format.SampleRate, new(reader.Metadata, eligible));
        await RunAsync(reader, options, control, new(archive.AcceptFrame, archive.AcceptProduct, callbacks?.Progress, () => { archive.AcceptSupplemental(); archive.Complete(); }, archive.AcceptSpectrum),
            cancellationToken).ConfigureAwait(false);
        return archive.DirectoryPath;
    }

    private async Task<ReplayDecodeOptions> AcquireAsync(IReplayIqSource reader, ReplayDecodeOptions options, List<ReplayFrame> supplemental, CancellationToken token, Action<string>? detail)
    {
        var prediction = options.FrequencyTrack is { Count: > 0 } knots ? new ReplayFrequencyTrack(knots) : null;
        long origin = options.FirstSample - (long)Math.Min(options.FirstSample, options.PreRollSeconds * reader.Format.SampleRate);
        double occupied = options.BandwidthHz ?? Math.Max(500, 2 * Math.Abs(_profile.DeviationHz) + 2 * _profile.Baud);
        double fskDeviation = _profile.Modulation.Equals("FSK", StringComparison.OrdinalIgnoreCase) ? _profile.DeviationHz : 0;
        if (options.AutoTune && prediction is null)
        {
            var candidates = new List<ReplayAutoTuneResult>();
            var tune = ReplayAutoTune.Estimate(reader, new(origin, options.EndSample ?? reader.SampleCount,
                options.OffsetHz, _profile.DownlinkHz, occupied, options.Conjugate, fskDeviation), token, candidates, (done, total) => detail?.Invoke($"Spectral acquisition {done}/{total}"));
            options = options with { OffsetHz = tune.OffsetHz, AutoTuneReport = tune };
            if (!_profile.SstvOnly && options.AfcSearchHz <= 0)
                options = await ReplayCandidateRecovery.SelectAsync(reader, options, ResolveIdentity(reader), _profile,
                    new(candidates, supplemental, detail), token).ConfigureAwait(false);
        }
        if (options.AfcSearchHz <= 0) return options;
        var report = ReplayAfcEstimator.Estimate(reader, new(origin, options.EndSample ?? reader.SampleCount,
            options.OffsetHz, prediction, options.Conjugate, options.AfcSearchHz, occupied, options.AfcMinPeakDb, fskDeviation), token, (done, total) => detail?.Invoke($"AFC trajectory {done}/{total}"));
        // With no confident estimate, leave the original trajectory exactly intact.
        return options with { FrequencyTrack = report.LockedRows > 0 ? report.Points : options.FrequencyTrack, AfcReport = report };
    }

    private ReplayIdentity ResolveIdentity(IReplayIqSource reader) =>
        _identity.RecordingStartUtc.HasValue ? _identity :
        _identity with { RecordingStartUtc = reader.Metadata.StartUtc };

    private async Task DecodeCoreAsync(IReplayIqSource reader, ReplayDecodeOptions options,
        ReplayOutput output, Func<double, CancellationToken, Task>? beforeBlock, CancellationToken token)
    {
        await using var decoder = new ReplayDecodeWorker(reader, options, ResolveIdentity(reader), _profile, output);
        await decoder.ProcessAsync(beforeBlock, token).ConfigureAwait(false);
    }
}
