using System.Globalization;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

/// <summary>Prepare an immutable, isolated attempt for either a station or a local DSP.</summary>
internal static class ReplayAttemptFactory
{
    internal static DspReplayStart Prepare(ReplayRecordingStore store, ReplayStart request)
    {
        var r = request.Clone();
        if (r.Input is null || r.Profile is null) throw new ArgumentException("Recording and protocol profile are required.");
        if (r.Input.StationRecording.Length > 0 && r.Input.RecordingId.Length == 0)
            r.Input.RecordingId = Guid.NewGuid().ToString("N");
        r.Input.RecordingId = ReplayRecordingStore.Id(r.Input.RecordingId);
        var info = store.Inspect(r.Input);
        Validate(r, info.SampleCount);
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
        return new DspReplayStart
        {
            Request = r, Job = job, SourcePath = store.Resolve(r.Input), ArchiveRoot = store.Root
        };
    }

    private static void Validate(ReplayStart r, long samples)
    {
        if (r.Profile.NoradId <= 0 || r.FirstSample < 0 || r.FirstSample >= samples ||
            (r.HasEndSample && (r.EndSample <= r.FirstSample || r.EndSample > samples)) ||
            !double.IsFinite(r.OffsetHz) || !double.IsFinite(r.Speed) || r.Speed < 0 ||
            (r.HasBandwidthHz && (!double.IsFinite(r.BandwidthHz) || r.BandwidthHz <= 0)))
            throw new ArgumentException("Invalid replay range, profile or tuning.");
        if (r.RecordingStartUtc.Length > 0 &&
            !DateTimeOffset.TryParse(r.RecordingStartUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _))
            throw new ArgumentException("Invalid recording start UTC.");
    }
}
