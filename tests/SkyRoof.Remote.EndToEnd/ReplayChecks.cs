using System.Net;
using System.Text;
using Google.Protobuf;
using SkyRoof.Remote.Ipc;
using SkyRoof.RemoteDesktop;

internal static class ReplayChecks
{
    private const string Root = "/api/v1/telemetry-replay";

    internal static async Task RunAsync(string pipe, Uri nativeUrl, string credential, HttpClient anonymous,
        HttpClient admin, FakeRigctld radio, string replayRoot)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = timeout.Token;
        using var local = new StationIpcClient(pipe);
        using var remote = StationIpcClient.ConnectRemote(nativeUrl, credential);
        using var denied = await anonymous.GetAsync(Root + "/jobs", ct);
        Require(denied.StatusCode == HttpStatusCode.Unauthorized, "Anonymous replay access allowed.");
        int txBefore = radio.Count("T 1"), rxBefore = radio.Count("T 0");
        byte[] iq = Tone();
        var input = new ReplayInput { RecordingId = Guid.NewGuid().ToString("N"), Format = "cf32", SampleRate = 48000 };
        await UploadAsync(local, admin, input, iq, ct);
        var info = await remote.InspectReplayAsync(input, ct);
        Require(info.SampleCount == iq.Length / 8 && info.SampleRate == 48000, "Remote inspect differs.");
        var viewport = new ReplayViewport { Input = input, FftSize = 1024, Rows = 8 };
        var spectrum = await PostAsync<ReplaySpectrumReply>(admin, "/spectrum", viewport, ct);
        Require(spectrum.Rows.Count == 8 && spectrum.Rows.All(row => Math.Abs(row.Dbfs[640] + 6.0206) < 0.03),
            "End-to-end spectrum has incorrect tone amplitude or bin.");
        var request = new ReplayStart
        {
            Input = input, Profile = new TelemetryRxConfiguration
            {
                Enabled = true, Satellite = "AO-73", NoradId = 39444, Modulation = "BPSK",
                Framing = "AO40FEC", Baud = 1200, Differential = true, Input = "iq-cf32"
            }, Speed = 1, OffsetHz = 6000
        };
        var job = await PostAsync<ReplayJob>(admin, "/start", request, ct);
        // Hold the original status open without delete sharing through cancellation.
        // A terminal commit must not depend on replacing an open file.
        using (var initial = OpenInitialStatus(replayRoot, job.AttemptId))
            await VerifyControlAsync(local, remote, job, ct);
        await VerifyRestartAtAsync(local, request, job, replayRoot, ct);
        request.Speed = 0;
        request.OffsetHz = 0;
        request.RecordingStartUtc = "2026-10-04T12:00:00Z";
        request.HistoricalDoppler = new ReplayHistoricalDoppler { CarrierHz = 145935000, CenterHz = 145929000,
            AlreadyDopplerCorrected = true };
        request.SessionId = job.SessionId;
        var next = await remote.StartReplayAsync(request, ct);
        Require(next.AttemptId != job.AttemptId && next.SessionId == job.SessionId &&
            next.RecordingId == job.RecordingId, "Attempt identity was not isolated.");
        var completed = await WaitAsync(local, next.AttemptId, "Completed", ct);
        Require(completed.SamplesConsumed == info.SampleCount, "Decode ended before EOF.");
        await VerifyArchiveAsync(local, admin, completed, ct);
        await VerifyDerivedExportAsync(admin, completed, ct);
        var playback = await local.ReplayResultsAsync(new ReplayPageRequest { AttemptId = completed.AttemptId, Stream = "spectrum" }, ct);
        Require(playback.Lines.Count > 0, "DSP playback spectrum missing.");
        using (var row = System.Text.Json.JsonDocument.Parse(playback.Lines[0]))
        {
            var bins = row.RootElement.GetProperty("bins").GetBytesFromBase64();
            Require(bins.Length == 1024 && Array.IndexOf(bins, bins.Max()) == 640 && Math.Abs(bins[640] - 174) <= 1,
                "Playback FFT must contain original IQ tone before frequency correction.");
        }
        await VerifyHistoricalAsync(local, request, ct);
        await VerifyBatchAsync(local, remote, request, ct);
        await VerifySegmentsAsync(local, remote, request, ct);
        await VerifyAfcAsync(local, request, ct);
        await VerifyAutoTuneAsync(local, request, ct);
        Require(txBefore == radio.Count("T 1") && rxBefore == radio.Count("T 0"),
            "Offline replay changed the real radio PTT.");
        Console.WriteLine("PASS: actual Host HTTP / Native WAN / Station pipe / DSP replay, upload resume, spectrum, pause/stop, attempt isolation and archive.");
    }

    private static async Task VerifyDerivedExportAsync(HttpClient admin, ReplayJob job, CancellationToken ct)
    {
        string attempt = job.AttemptId;
        var derived = await PostAsync<ReplayDerivedResult>(admin, "/reparse", new ReplayReparseRequest { AttemptId = attempt }, ct);
        using var listResponse = await admin.GetAsync(Root + "/jobs/" + attempt + "/derived", ct);
        listResponse.EnsureSuccessStatusCode();
        var list = JsonParser.Default.Parse<ReplayDerivedList>(await listResponse.Content.ReadAsStringAsync(ct));
        Require(list.Names.Contains(derived.Name), "Derived replay result not discoverable.");
        using var page = await admin.GetAsync(Root + "/jobs/" + attempt + "/results?stream=" + derived.Name + "&cursor=0", ct);
        page.EnsureSuccessStatusCode();
        var export = await PostAsync<ReplayExportReply>(admin, "/export", new ReplayExportRequest
        { AttemptId = attempt, Stream = derived.Name, Format = "pcap" }, ct);
        using var download = await admin.GetAsync(Root + "/jobs/" + attempt + "/artifact/" + export.Name, ct);
        download.EnsureSuccessStatusCode();
        byte[] bytes = await download.Content.ReadAsByteArrayAsync(ct);
        Require(bytes.Length >= 24 && System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes) == 0xa1b2c3d4u,
            "PCAP export header missing.");
    }

    private static async Task VerifyHistoricalAsync(StationIpcClient local, ReplayStart request, CancellationToken ct)
    {
        var fixture = TrackingChecks.Request();
        request.Profile.NoradId = 5;
        request.Profile.Satellite = "Historical TLE fixture";
        request.RecordingStartUtc = DateTimeOffset.FromUnixTimeMilliseconds(fixture.UtcUnixMilliseconds).ToString("O");
        request.HistoricalDoppler = new ReplayHistoricalDoppler
        {
            TleLine1 = fixture.TleLine1, TleLine2 = fixture.TleLine2,
            LatitudeDegrees = fixture.LatitudeDegrees, LongitudeDegrees = fixture.LongitudeDegrees,
            HeightMetres = fixture.HeightMetres, CarrierHz = 145900000, CenterHz = 145900000
        };
        var job = await local.StartReplayAsync(request, ct);
        await WaitAsync(local, job.AttemptId, "Completed", ct);
        using var output = new MemoryStream();
        await local.CopyReplayArtifactAsync(new ReplayArtifactRequest { AttemptId = job.AttemptId, Name = "attempt.json" }, output, ct);
        using var doc = System.Text.Json.JsonDocument.Parse(output.ToArray());
        var knots = doc.RootElement.GetProperty("options").GetProperty("frequencyTrack");
        Require(knots.GetArrayLength() == 9, "Historical trajectory knot count differs.");
        var first = knots[0].GetProperty("offsetHz").GetDouble();
        var last = knots[8].GetProperty("offsetHz").GetDouble();
        Require(double.IsFinite(first) && Math.Abs(first) > 1 && Math.Abs(first - last) > .01,
            "Historical orbit did not generate a changing frequency trajectory.");
    }

    private static async Task VerifyBatchAsync(StationIpcClient local, StationIpcClient remote, ReplayStart template, CancellationToken ct)
    {
        var request = new ReplayBatchRequest { SessionId = Guid.NewGuid().ToString("N") };
        foreach (double offset in new[] { -500.0, 500.0 })
        {
            var attempt = template.Clone();
            attempt.HistoricalDoppler = null;
            attempt.OffsetHz = offset;
            request.Attempts.Add(attempt);
        }
        var batch = await remote.StartReplayBatchAsync(request, ct);
        Require(batch.Entries.Count == 2 && batch.Entries.All(e => e.Job is not null && e.Error.Length == 0),
            "Grouped attempts did not start.");
        var compare = new ReplayCompareRequest();
        long physical = 0, hits = 0;
        foreach (var item in batch.Entries)
        {
            var job = await WaitAsync(local, item.Job.AttemptId, "Completed", ct);
            Require(job.SessionId == request.SessionId, "Batch session identity lost.");
            compare.AttemptIds.Add(job.AttemptId);
            physical += job.SourceReadSamples; hits += job.SharedCacheHitSamples;
        }
        Require(physical == 48000 * 8 && hits >= 48000 * 8, "Grouped 8-second source should be read physically only once.");
        var result = await remote.CompareReplayAsync(compare, ct);
        Require(result.Comparisons.Count == 2 && result.Comparisons.Select(c => c.OffsetHz).SequenceEqual(new[] { -500.0, 500.0 }) &&
            result.Comparisons.All(c => c.Job.State == "Completed" && c.FrameCount == c.VerifiedCount + c.FailedCrcCount + c.UnverifiedCount),
            "Batch comparison lost frozen parameters or counts.");
    }

    private static async Task VerifySegmentsAsync(StationIpcClient local, StationIpcClient remote, ReplayStart template, CancellationToken ct)
    {
        var request = template.Clone();
        request.HistoricalDoppler = null;
        request.RecordingStartUtc = "";
        request.SessionId = Guid.NewGuid().ToString("N");
        request.Input = new ReplayInput { Format = "segments" };
        request.Input.Segments.Add(new ReplaySegmentInput { Input = template.Input.Clone(), StartUtc = "2026-10-04T12:00:00Z" });
        request.Input.Segments.Add(new ReplaySegmentInput { Input = template.Input.Clone(), StartUtc = "2026-10-04T12:00:08Z", ContinuousWithPrevious = true });
        var changed = template.Input.Clone(); changed.SampleRate = 50000;
        request.Input.Segments.Add(new ReplaySegmentInput { Input = changed, StartUtc = "2026-10-04T12:00:30Z", ContinuousWithPrevious = true });
        var batch = await remote.StartReplaySegmentsAsync(request, ct);
        Require(batch.Entries.Count == 2 && batch.Entries.All(x => x.Job is not null && x.Error.Length == 0),
            "Segments were not partitioned at sample-rate/gap discontinuity.");
        var first = await WaitAsync(local, batch.Entries[0].Job.AttemptId, "Completed", ct);
        var second = await WaitAsync(local, batch.Entries[1].Job.AttemptId, "Completed", ct);
        Require(first.EndSample == 2L * 48000 * 8 && second.EndSample == 48000 * 8 &&
            first.SampleRate == 48000 && second.SampleRate == 50000 && first.SessionId == second.SessionId,
            "Wrong segment timeline or session identity.");
    }

    private static async Task VerifyAfcAsync(StationIpcClient local, ReplayStart template, CancellationToken ct)
    {
        var request = template.Clone();
        request.HistoricalDoppler = null;
        request.OffsetHz = 5600;
        request.AfcSearchHz = 800;
        request.BandwidthHz = 300;
        var next = await local.StartReplayAsync(request, ct);
        await WaitAsync(local, next.AttemptId, "Completed", ct);
        using var output = new MemoryStream();
        await local.CopyReplayArtifactAsync(new ReplayArtifactRequest { AttemptId = next.AttemptId, Name = "attempt.json" }, output, ct);
        using var doc = System.Text.Json.JsonDocument.Parse(output.ToArray());
        var options = doc.RootElement.GetProperty("options");
        Require(options.GetProperty("afcReport").GetProperty("lockedRows").GetInt32() == 8 &&
            Math.Abs(options.GetProperty("frequencyTrack")[1].GetProperty("offsetHz").GetDouble() - 400) < 20,
            "AFC did not apply measured 400 Hz residual.");
    }

    private static async Task VerifyAutoTuneAsync(StationIpcClient local, ReplayStart template, CancellationToken ct)
    {
        var request = template.Clone();
        request.HistoricalDoppler = null;
        request.FrequencyTrack.Clear();
        request.OffsetHz = 0;
        request.AfcSearchHz = 0;
        request.AutoTune = true;
        request.BandwidthHz = 300;
        var next = await local.StartReplayAsync(request, ct);
        var job = await WaitAsync(local, next.AttemptId, "Completed", ct);
        Require(job.HasAppliedOffsetHz && Math.Abs(job.AppliedOffsetHz - 6000) < 20 &&
            job.TuningBasis == "spectral-candidate", "Automatic acquisition did not expose actual measured offset.");
        using var output = new MemoryStream();
        await local.CopyReplayArtifactAsync(new ReplayArtifactRequest { AttemptId = next.AttemptId, Name = "attempt.json" }, output, ct);
        using var doc = System.Text.Json.JsonDocument.Parse(output.ToArray());
        Require(doc.RootElement.GetProperty("options").GetProperty("autoTuneReport").GetProperty("basis").GetString() ==
            "spectral-candidate", "Automatic acquisition evidence missing from archive.");
    }

    private static byte[] Tone()
    {
        using var memory = new MemoryStream();
        using var writer = new BinaryWriter(memory);
        for (int n = 0; n < 48000 * 8; n++)
        {
            var (sin, cos) = Math.SinCos(2 * Math.PI * n / 8);
            writer.Write((float)(0.5 * cos)); writer.Write((float)(0.5 * sin));
        }
        return memory.ToArray();
    }

    private static async Task UploadAsync(StationIpcClient local, HttpClient admin, ReplayInput input, byte[] bytes, CancellationToken ct)
    {
        int first = 1024 * 1024;
        var request = new ReplayUpload { RecordingId = input.RecordingId, TotalBytes = bytes.Length,
            Data = ByteString.CopyFrom(bytes, 0, first) };
        var receipt = await local.UploadReplayAsync(request, ct);
        Require(receipt.ReceivedBytes == first && !receipt.Complete, "First chunk failed.");
        var repeated = await local.UploadReplayAsync(request, ct);
        Require(repeated.ReceivedBytes == first, "Duplicate chunk was appended.");
        for (int offset = first; offset < bytes.Length; offset += first)
        {
            using var data = new ByteArrayContent(bytes, offset, Math.Min(first, bytes.Length - offset));
            using var response = await admin.PutAsync(Root + "/recordings/" + input.RecordingId +
                "?offset=" + offset + "&total=" + bytes.Length, data, ct);
            response.EnsureSuccessStatusCode();
            receipt = JsonParser.Default.Parse<ReplayUploadReceipt>(await response.Content.ReadAsStringAsync(ct));
        }
        Require(receipt.Complete && receipt.ReceivedBytes == bytes.Length, "Mixed transport upload failed.");
    }

    private static async Task VerifyControlAsync(StationIpcClient local, StationIpcClient remote, ReplayJob job, CancellationToken ct)
    {
        await WaitAsync(local, job.AttemptId, "Running", ct);
        var paused = await remote.ControlReplayAsync(new ReplayControl { AttemptId = job.AttemptId, Operation = "pause" }, ct);
        Require(paused.State == "Paused", "Pause not propagated.");
        await Task.Delay(250, ct);
        long position = (await local.ReplayStatusAsync(job.AttemptId, ct)).SamplesConsumed;
        await Task.Delay(250, ct);
        Require(position == (await local.ReplayStatusAsync(job.AttemptId, ct)).SamplesConsumed, "Paused worker advanced.");
        await remote.ControlReplayAsync(new ReplayControl { AttemptId = job.AttemptId, Operation = "resume" }, ct);
        await WaitAsync(local, job.AttemptId, "Running", ct);
        await local.ControlReplayAsync(new ReplayControl { AttemptId = job.AttemptId, Operation = "stop" }, ct);
        await WaitAsync(local, job.AttemptId, "Cancelled", ct);
    }

    private static FileStream OpenInitialStatus(string replayRoot, string attempt) =>
        new(Path.Combine(replayRoot, "jobs", attempt + ".status.json"), FileMode.Open, FileAccess.Read, FileShare.Read);

    private static async Task VerifyRestartAtAsync(StationIpcClient local, ReplayStart template, ReplayJob original, string replayRoot, CancellationToken ct)
    {
        var request = template.Clone();
        request.SessionId = original.SessionId;
        request.FirstSample = original.EndSample / 2;
        request.EndSample = original.EndSample;
        request.PreRollSeconds = 2;
        request.Speed = 2;
        var restarted = await local.StartReplayAsync(request, ct);
        using var initial = OpenInitialStatus(replayRoot, restarted.AttemptId);
        var completed = await WaitAsync(local, restarted.AttemptId, "Completed", ct);
        var history = await local.ListReplayJobsAsync(ct);
        Require(history.Jobs.Count(x => x.AttemptId == restarted.AttemptId && x.State == "Completed") == 1,
            "Terminal replay state not durable while initial status is open.");
        Require(restarted.AttemptId != original.AttemptId && restarted.SessionId == original.SessionId &&
            restarted.RecordingId == original.RecordingId, "Playback jump did not preserve recording/session identity.");
        Require(completed.FirstSample == request.FirstSample && completed.SamplesConsumed == original.EndSample,
            "Playback jump selected the wrong sample range.");
        Require((await local.ReplayStatusAsync(original.AttemptId, ct)).State == "Cancelled",
            "Playback jump overwrote original attempt.");
    }

    private static async Task VerifyArchiveAsync(StationIpcClient local, HttpClient admin, ReplayJob job, CancellationToken ct)
    {
        var history = await local.ListReplayJobsAsync(ct);
        Require(history.Jobs.Any(x => x.AttemptId == job.AttemptId && x.State == "Completed"), "Terminal status not durable.");
        var page = await local.ReplayResultsAsync(new ReplayPageRequest { AttemptId = job.AttemptId, Stream = "frames" }, ct);
        Require(page.NextCursor >= 0, "Invalid archive page.");
        var rawPage = await local.ReplayResultsAsync(new ReplayPageRequest { AttemptId = job.AttemptId, Stream = "raw-frames" }, ct);
        Require(rawPage.NextCursor >= 0, "Invalid raw archive page.");
        using var rawResponse = await admin.GetAsync(Root + "/jobs/" + job.AttemptId + "/artifact/raw-frames.jsonl", ct);
        rawResponse.EnsureSuccessStatusCode();
        using var file = new MemoryStream();
        await local.CopyReplayArtifactAsync(new ReplayArtifactRequest { AttemptId = job.AttemptId, Name = "attempt.json" }, file, ct);
        var content = Encoding.UTF8.GetString(file.ToArray());
        Require(content.Contains("OfflineReplay", StringComparison.Ordinal) && content.Contains("AO-73", StringComparison.Ordinal),
            "Wrong attempt manifest.");
        using var response = await admin.GetAsync(Root + "/jobs/" + job.AttemptId + "/artifact/completed.json", ct);
        response.EnsureSuccessStatusCode();
        Require((await response.Content.ReadAsStringAsync(ct)).Contains("completedUtc", StringComparison.Ordinal), "Completion marker missing.");
    }

    private static async Task<ReplayJob> WaitAsync(StationIpcClient client, string attempt, string state, CancellationToken ct)
    {
        while (true)
        {
            var job = await client.ReplayStatusAsync(attempt, ct);
            if (job.State == state) return job;
            if (job.State is "Failed" or "Interrupted" or "Completed" or "Cancelled")
                throw new InvalidDataException($"Expected {state}, got {job.State}: {job.Detail}");
            await Task.Delay(100, ct);
        }
    }

    private static async Task<T> PostAsync<T>(HttpClient client, string path, IMessage request, CancellationToken ct)
        where T : IMessage<T>, new()
    {
        using var body = new StringContent(JsonFormatter.Default.Format(request), Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(Root + path, body, ct);
        response.EnsureSuccessStatusCode();
        return JsonParser.Default.Parse<T>(await response.Content.ReadAsStringAsync(ct));
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }
}
