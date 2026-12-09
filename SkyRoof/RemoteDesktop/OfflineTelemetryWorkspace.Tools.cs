using System.Globalization;
using System.Text.Json;
using Google.Protobuf;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class OfflineTelemetryWorkspace
{
    private readonly ListView _segmentsList = new() { Width = 740, Height = 170, View = View.Details,
        FullRowSelect = true, MultiSelect = false, CheckBoxes = true };
    private readonly CheckBox _autoRecover = new() { Text = "Automatically recover ARICA-2 images after file session", AutoSize = true, Checked = true };
    private string[] _autoRecoveryJobs = [];
    private bool _recovering;
    private readonly CheckedListBox _recoveryList = new() { Width = 740, Height = 150, CheckOnClick = true };
    private sealed record SegmentChoice(string Name, ReplayRecordingInfo Info, ReplaySegmentInput Segment);

    private void BuildSegmentControls(FlowLayoutPanel flow)
    {
        _segmentsList.Columns.Add("Recording", 270);
        _segmentsList.Columns.Add("Sample rate", 90);
        _segmentsList.Columns.Add("Duration (s)", 100);
        _segmentsList.Columns.Add("UTC", 230);
        flow.Controls.Add(LabelFor("Segmented recording session"));
        flow.Controls.Add(LabelFor("Check only phase-continuous files after the first"));
        flow.Controls.Add(_segmentsList);
        flow.Controls.Add(Row(ButtonFor("Add recording files", ChooseSegmentsAsync),
            ButtonFor("Add inspected recording", AddSegmentAsync),
            ButtonFor("Move up", () => MoveSegmentAsync(-1)), ButtonFor("Move down", () => MoveSegmentAsync(1)),
            ButtonFor("Edit segment", EditSegmentAsync), ButtonFor("Remove", RemoveSegmentAsync),
            ButtonFor("Start segment session", () => RunOperationAsync(StartSegmentsAsync))));
        _segmentsList.ItemChecked += (_, _) => RefreshCommands();
    }

    private async Task ChooseSegmentsAsync()
    {
        using var dialog = new OpenFileDialog { Multiselect = true,
            Filter = "IQ recordings|*.wav;*.rf64;*.sigmf-data;*.iq;*.cf32;*.cs16;*.cu8;*.raw;*.bin|All files|*.*" };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            await RunOperationAsync(token => ImportSegmentsAsync(dialog.FileNames, token));
    }

    private async Task ImportSegmentsAsync(string[] paths, CancellationToken token)
    {
        int rawRate = (int)_rate.Value;
        bool bigEndian = _bigEndian.Checked, swapIq = _swap.Checked;
        if (paths.Any(path => Path.GetExtension(path).ToLowerInvariant() is not (".wav" or ".rf64" or ".sigmf-data")))
        {
            using var dialog = new RemoteLocalizedForm { Text = "Raw recording settings", Width = 450, Height = 180, StartPosition = FormStartPosition.CenterParent };
            var rate = Number(1, int.MaxValue, rawRate);
            var endian = new CheckBox { Text = "Big endian", AutoSize = true, Checked = bigEndian };
            var swap = new CheckBox { Text = "Swap IQ", AutoSize = true, Checked = swapIq };
            var apply = new Button { Text = "Apply", DialogResult = DialogResult.OK, AutoSize = true };
            var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown };
            flow.Controls.Add(Row(LabelFor("Sample rate"), rate, endian, swap)); flow.Controls.Add(apply);
            dialog.Controls.Add(flow); dialog.AcceptButton = apply;
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            rawRate = (int)rate.Value; bigEndian = endian.Checked; swapIq = swap.Checked;
        }
        foreach (string path in paths)
        {
            string extension = Path.GetExtension(path).ToLowerInvariant();
            string format = path.EndsWith(".if.wav", StringComparison.OrdinalIgnoreCase) ? "real-if" :
                extension == ".sigmf-data" ? "sigmf" : extension is ".wav" or ".rf64" ? "wave" :
                extension is ".cs16" or ".cu8" ? extension[1..] : "cf32";
            string sidecar = extension == ".sigmf-data" ? Path.ChangeExtension(path, ".sigmf-meta") : path + ".json";
            string metadata = File.Exists(sidecar) ? await File.ReadAllTextAsync(sidecar, token) : "";
            var source = new ReplayInput { RecordingId = Guid.NewGuid().ToString("N"),
                StationRecording = _localFiles ? path : "", Format = format, SampleRate = rawRate,
                BigEndian = bigEndian, SwapIq = swapIq, MetadataJson = metadata };
            if (!_localFiles) await UploadPathAsync(path, source.RecordingId, token);
            var info = await _client.InspectReplayAsync(source, token);
            AddSegment(Path.GetFileName(path), info, "");
            if (_segmentsList.Items.Count == 1)
            {
                _file = path; _recordingId = info.Input.RecordingId;
                _stationFiles.SelectedIndex = -1;
                ResetRecording(path);
                _format.SelectedItem = format;
                _metadataJson = metadata;
                _rate.Value = source.SampleRate; _bigEndian.Checked = source.BigEndian; _swap.Checked = source.SwapIq;
                // Inspect sets the current preview and infers the decoder using this file.
                await InspectAsync(token);
            }
        }
        _recordingSummary.Text = $"{_segmentsList.Items.Count} " + RemoteUi.Text("recordings ready");
        RefreshCommands();
    }

    private Task AddSegmentAsync()
    {
        if (_info is null) throw new InvalidOperationException("Inspect recording first.");
        if (!_segmentsList.Items.Cast<ListViewItem>().Any(item => item.Tag is SegmentChoice choice && choice.Info.Input.RecordingId == _info.Input.RecordingId))
            AddSegment(Path.GetFileName(_source.Text), _info, _utc.Text.Trim());
        RefreshCommands();
        return Task.CompletedTask;
    }

    private void AddSegment(string name, ReplayRecordingInfo info, string utc)
    {
        var segment = new ReplaySegmentInput { Input = info.Input.Clone(), StartUtc = utc };
        if (!string.IsNullOrWhiteSpace(info.MetadataJson))
        {
            using var doc = JsonDocument.Parse(info.MetadataJson);
            if (utc.Length == 0) segment.StartUtc = ReadText(doc.RootElement, "startUtc") ?? "";
            if (doc.RootElement.TryGetProperty("captures", out var captures) && captures.ValueKind == JsonValueKind.Array)
            {
                var centers = captures.EnumerateArray().Where(c=>c.TryGetProperty("centerHz",out var hz)&&hz.ValueKind==JsonValueKind.Number)
                    .Select(c=>c.GetProperty("centerHz").GetDouble()).Distinct().ToArray();
                if (centers.Length == 1) segment.CenterHz = centers[0];
            }
        }
        var item = new ListViewItem([name, info.SampleRate.ToString("N0"), (info.SampleCount / (double)info.SampleRate).ToString("F1"), segment.StartUtc])
        { Tag = new SegmentChoice(name, info, segment) };
        _segmentsList.Items.Add(item);
    }

    private Task MoveSegmentAsync(int direction)
    {
        if (_segmentsList.SelectedItems.Count == 0) return Task.CompletedTask;
        var item = _segmentsList.SelectedItems[0]; int next = item.Index + direction;
        if (next < 0 || next >= _segmentsList.Items.Count) return Task.CompletedTask;
        _segmentsList.Items.Remove(item); _segmentsList.Items.Insert(next, item); item.Selected = true;
        return Task.CompletedTask;
    }

    private Task RemoveSegmentAsync()
    {
        if (_segmentsList.SelectedItems.Count > 0) _segmentsList.Items.Remove(_segmentsList.SelectedItems[0]);
        RefreshCommands();
        return Task.CompletedTask;
    }

    private Task EditSegmentAsync()
    {
        if (_segmentsList.SelectedItems.Count == 0 || _segmentsList.SelectedItems[0].Tag is not SegmentChoice choice)
            return Task.CompletedTask;
        var item = _segmentsList.SelectedItems[0];
        using var dialog = new RemoteLocalizedForm { Text = "Edit segment", Width = 520, Height = 240, StartPosition = FormStartPosition.CenterParent };
        var utc = new TextBox { Width = 340, Text = choice.Segment.StartUtc };
        var center = new TextBox { Width = 180, Text = choice.Segment.HasCenterHz ? choice.Segment.CenterHz.ToString(CultureInfo.InvariantCulture) : "" };
        var offset = new TextBox { Width = 180, Text = choice.Segment.HasOffsetHz ? choice.Segment.OffsetHz.ToString(CultureInfo.InvariantCulture) : "" };
        var apply = new Button { Text = "Apply", DialogResult = DialogResult.OK };
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        flow.Controls.Add(Row(LabelFor("UTC"), utc)); flow.Controls.Add(Row(LabelFor("Recording center Hz"), center));
        flow.Controls.Add(Row(LabelFor("Offset Hz"), offset)); flow.Controls.Add(apply); dialog.Controls.Add(flow); dialog.AcceptButton = apply;
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            double? c = OptionalNumber(center.Text), o = OptionalNumber(offset.Text);
            choice.Segment.StartUtc = utc.Text.Trim();
            if (c.HasValue) choice.Segment.CenterHz = c.Value; else choice.Segment.ClearCenterHz();
            if (o.HasValue) choice.Segment.OffsetHz = o.Value; else choice.Segment.ClearOffsetHz();
            item.SubItems[3].Text = choice.Segment.StartUtc;
        }
        return Task.CompletedTask;
    }

    private static double? OptionalNumber(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) || !double.IsFinite(number))
            throw new ArgumentException("Enter valid time and frequency values");
        return number;
    }

    private async Task StartSegmentsAsync(CancellationToken token)
    {
        if (_segmentsList.Items.Count == 0) throw new InvalidOperationException("Add recording files");
        var request = BuildRequest(segments: true);
        request.Input = new ReplayInput { Format = "segments" };
        foreach (ListViewItem item in _segmentsList.Items)
        {
            if (item.Tag is not SegmentChoice choice) continue;
            VerifySegmentSatellite(choice, request.Profile.NoradId);
            var segment = choice.Segment.Clone();
            segment.ContinuousWithPrevious = request.Input.Segments.Count > 0 && item.Checked;
            request.Input.Segments.Add(segment);
        }
        var reply = await _client.StartReplaySegmentsAsync(request, token);
        var jobs = reply.Entries.Where(e => e.Job is not null).Select(e => e.Job).ToArray();
        _batchIds = jobs.Select(j => j.AttemptId).ToArray();
        SetTransport(jobs);
        _autoRecoveryJobs = _autoRecover.Checked && request.Profile.NoradId == 68796 && jobs.Length > 1 ? _batchIds.ToArray() : [];
        foreach (var job in jobs) _history.Items.Add(new JobChoice(job));
        if (jobs.Length > 0) { SelectAttempt(jobs[0].AttemptId); ShowJob(jobs[0]); }
        _status.Text = string.Join("; ", reply.Entries.Where(e => e.Error.Length > 0).Select(e => e.Error));
    }

    private static void VerifySegmentSatellite(SegmentChoice choice, int norad)
    {
        if (string.IsNullOrWhiteSpace(choice.Info.MetadataJson)) return;
        using var doc = JsonDocument.Parse(choice.Info.MetadataJson);
        if (!doc.RootElement.TryGetProperty("events", out var events) || events.ValueKind != JsonValueKind.Array) return;
        if (events.EnumerateArray().Any(e => e.TryGetProperty("noradId", out var n) && n.ValueKind == JsonValueKind.Number &&
            n.TryGetInt32(out int id) && id > 0 && id != norad))
            throw new ArgumentException("Selected recordings contain different satellites. Decode them separately.");
    }

    private void BuildRecoveryControls(FlowLayoutPanel flow)
    {
        flow.Controls.Add(LabelFor("ARICA-2 joint recovery"));
        flow.Controls.Add(_autoRecover);
        flow.Controls.Add(_recoveryList);
        flow.Controls.Add(Row(ButtonFor("Refresh completed recordings", RefreshRecoveryAsync),
            ButtonFor("Recover images", () => RunOperationAsync(RecoverAricaAsync))));
    }

    private async Task RefreshRecoveryAsync()
    {
        var history = await _client.ListReplayJobsAsync(_lifetime.Token);
        var checkedIds = _recoveryList.CheckedItems.Cast<JobChoice>().Select(j=>j.Job.AttemptId).ToHashSet();
        _recoveryList.Items.Clear();
        foreach (var job in history.Jobs.Where(j=>j.State=="Completed" && j.Satellite.Equals("ARICA-2",StringComparison.OrdinalIgnoreCase)))
            _recoveryList.Items.Add(new JobChoice(job), checkedIds.Contains(job.AttemptId) || job.AttemptId == _attempt);
    }

    private Task RecoverAricaAsync(CancellationToken token) => RecoverSourcesAsync(
        _recoveryList.CheckedItems.Cast<JobChoice>().Select(item => item.Job.AttemptId), token);

    private async Task RecoverSourcesAsync(IEnumerable<string> ids, CancellationToken token)
    {
        var request = new ReplayAricaRecoveryRequest();
        request.AttemptIds.AddRange(ids);
        var job = await _client.RecoverAricaAsync(request, token);
        _history.Items.Add(new JobChoice(job));
        SelectAttempt(job.AttemptId); SetTransport([job]); ShowJob(job); _tabs.SelectedIndex = 1;
    }

    private async Task PollAutoRecoveryAsync()
    {
        if (_recovering || _operation is not null || !_autoRecover.Checked || _autoRecoveryJobs.Length == 0) return;
        _recovering = true;
        try
        {
            var jobs = await Task.WhenAll(_autoRecoveryJobs.Select(id => _client.ReplayStatusAsync(id, _lifetime.Token)));
            if (jobs.Any(j => j.State is not ("Completed" or "Failed" or "Cancelled" or "Interrupted"))) return;
            _autoRecoveryJobs = [];
            var completed = jobs.Where(j => j.State == "Completed").Select(j => j.AttemptId).ToArray();
            if (completed.Length > 1) await RecoverSourcesAsync(completed, _lifetime.Token);
        }
        finally { _recovering = false; }
    }
}
