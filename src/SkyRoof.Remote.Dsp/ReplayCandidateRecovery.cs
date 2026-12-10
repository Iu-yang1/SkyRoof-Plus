using SkyRoof.Remote.Foundation.Signals;
using SkyRoof.Remote.Ipc;
using VE3NEA.SkyTlm.Core;

namespace SkyRoof.Remote.Dsp;

internal sealed record ReplaySoftBurst(double RecordingSeconds, float[] Soft);
internal sealed record ReplayCandidateScore(double OffsetHz, int VerifiedPayloads, string Basis);

/// <summary>Short independent modem trials from the same recording; only CRC evidence can displace
/// the initial spectral choice. Never combines unrelated recordings or no-FCS voice frames.</summary>
internal static class ReplayCandidateRecovery
{
    private sealed record Trial(ReplayAutoTuneResult Tune, List<ReplayFrame> Frames, List<ReplaySoftBurst> Soft)
    {
        internal int Score => Frames.Select(f => Convert.ToHexString(f.Frame.Bytes)).Distinct().Count();
    }

    internal sealed record Evidence(List<ReplayAutoTuneResult> Alternatives, List<ReplayFrame> Supplemental, Action<string>? Detail);

    internal static async Task<ReplayDecodeOptions> SelectAsync(IReplayIqSource reader, ReplayDecodeOptions options,
        ReplayIdentity identity, TelemetryRxConfiguration profile, Evidence evidence, CancellationToken token)
    {
        var primary = options.AutoTuneReport ?? throw new InvalidOperationException("Frequency acquisition has no primary candidate.");
        int rate = reader.Format.SampleRate;
        double step = Math.Max(80, profile.Baud * .5);
        // UNNE 48 kHz corpus is centered live-modem baseband; other protocols retain measured acquisition on ties.
        var baseline = TelemetryModem.IsUnne(profile) && rate == 48000 && primary.Basis != "recorded-center"
            ? new ReplayAutoTuneResult(0, "recorded-baseband", null) : primary;
        var choices = new List<ReplayAutoTuneResult> { baseline };
        foreach (var candidate in new[] { primary, new ReplayAutoTuneResult(0, "recorded-baseband", null) }.Concat(evidence.Alternatives).Concat(new[]
        {
            new ReplayAutoTuneResult(primary.OffsetHz - step, "frequency-refinement", null),
            new ReplayAutoTuneResult(primary.OffsetHz + step, "frequency-refinement", null)
        }))
        {
            if (choices.Count == 4) break;
            if (Math.Abs(candidate.OffsetHz) + (options.BandwidthHz ?? 0) / 2 >= rate / 2.0 ||
                choices.Any(c => Math.Abs(c.OffsetHz - candidate.OffsetHz) < 30)) continue;
            choices.Add(candidate);
        }
        // A full-length pass must not be blocked by up to 144 recording seconds of
        // preflight demodulation. Keep completed trials, then start real playback.
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(5));
        var completed = new List<Trial>();
        for (int i = 0; i < choices.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            evidence.Detail?.Invoke($"CRC frequency trial {i + 1}/{choices.Count} · {choices[i].OffsetHz:F1} Hz");
            try { completed.Add(await ProbeAsync(reader, options, identity, profile, choices[i], budget.Token).ConfigureAwait(false)); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && budget.IsCancellationRequested) { break; }
        }
        token.ThrowIfCancellationRequested();
        if (completed.Count == 0) return options with { OffsetHz = baseline.OffsetHz, AutoTuneReport = baseline };
        var trials = completed.ToArray();
        var winner = trials.OrderByDescending(t => t.Score).First();
        // Preserve the trusted/initial result on a tie or lack of any valid frame.
        options = options with { OffsetHz = winner.Tune.OffsetHz,
            AutoTuneReport = winner.Score > trials[0].Score ? winner.Tune with { Basis = "crc-selected" } : winner.Tune };
        if (TelemetryModem.IsUnne(profile))
            AddUnneEvidence(trials, winner, evidence.Supplemental, profile, identity, rate);
        return options with { CandidateScores = trials.Select(t => new ReplayCandidateScore(t.Tune.OffsetHz, t.Score, t.Tune.Basis)).ToArray() };
    }

    private static async Task<Trial> ProbeAsync(IReplayIqSource reader, ReplayDecodeOptions options, ReplayIdentity identity,
        TelemetryRxConfiguration profile, ReplayAutoTuneResult tune, CancellationToken token)
    {
        var frames = new List<ReplayFrame>();
        var soft = new List<ReplaySoftBurst>();
        var decoderProfile = profile.Clone();
        decoderProfile.DecodeMedia = decoderProfile.DecodeSstv = false;
        int rate = reader.Format.SampleRate;
        long first = options.FirstSample, end = options.EndSample ?? reader.SampleCount;
        long duration = end - first;
        long span = Math.Min(duration, (duration > 60L * rate ? TelemetryModem.IsUnne(profile) ? 9L : 4L : 12L) * rate);
        int windows = (int)Math.Min(duration > 60L * rate ? 2 : 3, Math.Max(1, duration / Math.Max(1, span)));
        for (int i = 0; i < windows; i++)
        {
            token.ThrowIfCancellationRequested();
            long at = first + (long)((Int128)(end - first - span) * i / Math.Max(1, windows - 1));
            var probe = options with { OffsetHz = tune.OffsetHz, FirstSample = at, EndSample = at + span, PreRollSeconds = 0 };
            var output = new ReplayOutput(f => { if (f.Frame.CrcValid == true && !f.InnerTransport) frames.Add(f); }, _ => { },
                SoftBurst: s => { if (soft.Count < 128) soft.Add(s); });
            await using var worker = new ReplayDecodeWorker(reader, probe, identity, decoderProfile, output);
            await worker.ProcessAsync(null, token).ConfigureAwait(false);
        }
        return new(tune, frames, soft);
    }

    private static void AddUnneEvidence(Trial[] trials, Trial winner, List<ReplayFrame> supplemental,
        TelemetryRxConfiguration profile, ReplayIdentity identity, int rate)
    {
        // Alternate estimates within the same occupied channel only.
        var nearby = trials.Where(t => Math.Abs(t.Tune.OffsetHz - winner.Tune.OffsetHz) <= Math.Max(profile.Baud, profile.DeviationHz / 2)).ToArray();
        foreach (var trial in nearby)
            supplemental.AddRange(trial.Frames.Where(f => f.RecordingSeconds is not null).Select(f => f with { RecoverySource = "alternate-frequency-trial" }));
        for (int i = 0; i < nearby.Length; i++)
            for (int j = i + 1; j < nearby.Length; j++)
                CombinePair(nearby[i], nearby[j], supplemental, profile.Baud, identity, rate);
    }

    private static void CombinePair(Trial a, Trial b, List<ReplayFrame> output, double baud, ReplayIdentity identity, int rate)
    {
        foreach (var left in a.Soft)
        foreach (var right in b.Soft.Where(s => Math.Abs(s.RecordingSeconds - left.RecordingSeconds) < .25))
        foreach (var p in Unne1bDeframer.SoftPackets(left.Soft))
        foreach (var q in Unne1bDeframer.SoftPackets(right.Soft))
        {
            double x = left.RecordingSeconds + p.BitOffset / baud;
            double y = right.RecordingSeconds + q.BitOffset / baud;
            if (Math.Abs(x - y) > 3 / baud || x < 0 || y < 0) continue;
            if (Unne1bDeframer.Combine(p, q) is not { } frame) continue;
            double at = (x + y) / 2;
            output.Add(new(identity, frame with { CfoHz = float.NaN, SnrDb = float.NaN },
                false, (long)Math.Round(at * rate), DateTimeOffset.UtcNow, at, "aligned-soft-hypotheses"));
        }
    }
}
