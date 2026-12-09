using System.Globalization;
using SkyRoof.Orbit.Contracts;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

/// <summary>Prepare an immutable, isolated attempt for either a station or a local DSP.</summary>
internal static class ReplayAttemptFactory
{
    internal static DspReplayStart Prepare(ReplayRecordingStore store, ReplayStart request, IOrbitBackend? backend = null)
    {
        var r = request.Clone();
        if (r.Input is null || r.Profile is null) throw new ArgumentException("Recording and protocol profile are required.");
        var info = store.Inspect(r.Input);
        r.Input = info.Input;
        Validate(r, info.SampleCount);
        ReplayHistoricalTrack.Resolve(r, info, backend);
        if (r.FrequencyTrack.Count > 0) r.AutoTune = false;
        string now = DateTimeOffset.UtcNow.ToString("O");
        var job = new ReplayJob
        {
            AttemptId = Guid.NewGuid().ToString("N"),
            SessionId = r.SessionId.Length == 0 ? Guid.NewGuid().ToString("N") : ReplayRecordingStore.Id(r.SessionId),
            RecordingId = r.Input.RecordingId, Satellite = r.Profile.Satellite,
            State = "Ready", StartedUtc = now, UpdatedUtc = now, FirstSample = r.FirstSample,
            SamplesConsumed = r.FirstSample, SampleRate = info.SampleRate,
            EndSample = r.HasEndSample ? r.EndSample : info.SampleCount
        };
        r.SessionId = job.SessionId;
        r.Profile.Input = "iq-cf32";
        r.Profile.KissPort = 0;
        r.Profile.UploadSatnogs = false;
        store.CreateAttempt(job, r);
        var paths = store.ResolveSources(r.Input);
        var start = new DspReplayStart { Request = r, Job = job, SourcePath = paths[0], ArchiveRoot = store.Root };
        start.SourcePaths.AddRange(paths);
        return start;
    }

    private static void Validate(ReplayStart r, long samples)
    {
        if (r.Profile.NoradId <= 0 || r.FirstSample < 0 || r.FirstSample >= samples ||
            (r.HasEndSample && (r.EndSample <= r.FirstSample || r.EndSample > samples)) ||
            !double.IsFinite(r.OffsetHz) || !double.IsFinite(r.Speed) || r.Speed < 0 ||
            !double.IsFinite(r.AfcSearchHz) || r.AfcSearchHz < 0 || !double.IsFinite(r.AfcMinPeakDb) || r.AfcMinPeakDb < 0 ||
            (r.HasPreRollSeconds && (!double.IsFinite(r.PreRollSeconds) || r.PreRollSeconds < 0)) ||
            (r.HasBandwidthHz && (!double.IsFinite(r.BandwidthHz) || r.BandwidthHz <= 0)))
            throw new ArgumentException("Invalid replay range, profile or tuning.");
        if (r.RecordingStartUtc.Length > 0 &&
            !DateTimeOffset.TryParse(r.RecordingStartUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _))
            throw new ArgumentException("Invalid recording start UTC.");
    }
}
