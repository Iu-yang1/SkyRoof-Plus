using System.Globalization;
using System.Text.Json;
using Google.Protobuf;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcForm
{
    private readonly TextBox stationAutoJob = new() { Width = 230 };
    private CancellationTokenSource? stationAutoObserver;

    private Control CreateStationAutoRow() => Row("Station Job ID", stationAutoJob,
        ActionButton("START DETACHED JOB", StartStationAutoJobAsync),
        ActionButton("RECONNECT", ReconnectStationAutoJobAsync),
        ActionButton("STOP STATION JOB", StopStationAutoJobAsync));

    private AutoQsoStart BuildStationAutoJob()
    {
        bool q65 = autoMode.Text == "Q65";
        string moon = q65 ? autoTrackingJob.Text.Trim() : "";
        var request = new AutoQsoStart
        {
            Mode = autoMode.Text, Call = autoCall.Text.Trim(), Grid = autoGrid.Text.Trim(),
            Target = autoTarget.Text.Trim(), Attempts = (int)autoAttempts.Value,
            FrequencyHz = moon.Length > 0 ? 0 : long.Parse(autoFrequency.Text, CultureInfo.InvariantCulture),
            TrackingJobId = moon, AudioHz = float.Parse(digitalAudioHz.Text, CultureInfo.InvariantCulture),
            Gain = float.Parse(digitalGain.Text, CultureInfo.InvariantCulture), Odd = digitalOdd.Checked,
            Detached = true
        };
        if (q65)
        {
            request.Rx = JsonParser.Default.Parse<Q65RxConfiguration>(q65Config.Text);
            request.Rx.Submode = q65Submode.Text.Trim();
            request.Rx.RxHz = request.AudioHz;
        }
        ApplyNativeAutoFields(request);
        return request;
    }

    private async Task StartStationAutoJobAsync()
    {
        if (stationAutoObserver is not null || digitalCancellation is not null) return;
        if (MessageBox.Show(this, "This station job continues after closing the client. Stop it explicitly to cancel. Continue?",
            "Detached automatic QSO", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
        var request = BuildStationAutoJob();
        var job = await client.StartAutoQsoJobAsync(request, lifetime.Token);
        stationAutoJob.Text = job.JobId;
        await ObserveStationAutoJobAsync(job.JobId, request);
    }

    private async Task ReconnectStationAutoJobAsync()
    {
        if (stationAutoObserver is not null || digitalCancellation is not null) return;
        string id = stationAutoJob.Text.Trim();
        if (id.Length == 0)
        {
            var active = await client.ActiveAutoQsoJobAsync(lifetime.Token);
            id = active.JobId;
        }
        if (id.Length == 0) throw new InvalidOperationException("No active station job. Enter a saved Job ID.");
        stationAutoJob.Text = id;
        await ObserveStationAutoJobAsync(id, null);
    }

    private async Task ObserveStationAutoJobAsync(string id, AutoQsoStart? request)
    {
        using var source = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        stationAutoObserver = source;
        long after = 0;
        autoEvents.Clear();
        try
        {
            while (!source.IsCancellationRequested)
            {
                var page = await client.AutoQsoJobEventsAsync(id, after, source.Token);
                if (IsDisposed) return;
                autoStatus.Text = id + " · " + page.Status.State;
                foreach (var item in page.Events)
                {
                    after = item.Sequence;
                    using var json = JsonDocument.Parse(item.Json);
                    ShowAutoEvent(json.RootElement);
                    if (request is not null && item.State == "completed")
                        RememberAutoQso(json.RootElement, request.Mode, request.Call, request.Grid, request.TrackingJobId.Length > 0);
                }
                if (!page.Status.Running && after >= page.Status.LastSequence) break;
                await Task.Delay(250, source.Token);
            }
        }
        finally { stationAutoObserver = null; }
    }

    private async Task StopStationAutoJobAsync()
    {
        string id = stationAutoJob.Text.Trim();
        if (id.Length == 0) throw new InvalidOperationException("Select the station job ID.");
        var result = await client.StopAutoQsoJobAsync(id, lifetime.Token);
        autoStatus.Text = id + " · " + result.State;
    }
}
