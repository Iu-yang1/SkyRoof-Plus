using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using SkyRoof.Remote.Ipc;
using SkyRoof.RemoteDesktop;
using SkyRoof.SSTV;

namespace SkyRoof;

public sealed partial class SstvConsolePanel
{
    private double sstvRfDelayMs;
    private void OpenSstvRfTune()
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stationLifetime.Token);
        using var dialog = new Form { Text = "SSTV RF / RIT", Width = 500, Height = 260, StartPosition = FormStartPosition.CenterParent };
        var delay = new NumericUpDown { Minimum = 0, Maximum = 10000, DecimalPlaces = 1,
            Value = (decimal)sstvRfDelayMs, Width = 120 };
        var label = new Label { AutoSize = true, MaximumSize = new System.Drawing.Size(450, 0),
            Text = "Measured AF path delay (ms). USB/LSB only. FM uses AF correction. RX only; no TX frequency changes." };
        var tune = new Button { Text = "Apply fresh sync to RX / RIT", AutoSize = true };
        var status = new Label { AutoSize = true, MaximumSize = new System.Drawing.Size(450, 0) };
        var controls = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Padding = new Padding(12), AutoScroll = true };
        controls.Controls.AddRange([label, delay, tune, status]);
        dialog.Controls.Add(controls);
        dialog.FormClosed += (_, _) => lifetime.Cancel();
        tune.Click += async (_, _) =>
        {
            tune.Enabled = false;
            try
            {
                sstvRfDelayMs = (double)delay.Value;
                status.Text = "Waiting for fresh sync observation…";
                string result = station is { } client
                    ? await TuneStationSstvAsync(client, sstvRfDelayMs, lifetime.Token)
                    : await TuneLocalSstvAsync(sstvRfDelayMs, lifetime.Token);
                if (!dialog.IsDisposed) status.Text = result;
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (Exception error) { if (!dialog.IsDisposed) status.Text = error.Message; }
            finally { if (!dialog.IsDisposed) tune.Enabled = true; }
        };
        dialog.ShowDialog(this);
    }

    private async Task<SstvTimedFrequencyObservation> WaitSstvObservationAsync(DateTime earliest, double delay,
        Action? poll, CancellationToken token)
    {
        var initial = receiveSession.FrequencyObservation;
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(12))
        {
            token.ThrowIfCancellationRequested();
            if (!receiveSession.IsRunning) throw new InvalidOperationException("Start SSTV RX first.");
            poll?.Invoke();
            var next = receiveSession.FrequencyObservation;
            if (next is not null && next.SampleUtc.AddMilliseconds(-delay) >= earliest &&
                (initial is null || next.Session != initial.Session || next.SampleIndex != initial.SampleIndex))
                return next;
            await Task.Delay(100, token);
        }
        throw new TimeoutException("No new SSTV line sync in the observation window.");
    }

    private async Task<string> TuneStationSstvAsync(IStationClient client, double delay, CancellationToken token)
    {
        var job = await client.TrackingAsync(token);
        var before = await client.ReadRadioAsync(token);
        if (before.ActualPtt || before.ActiveTransactionId.Length != 0 || SstvRfTuneGeometry.Side(before.RxMode) == 0)
            throw new InvalidOperationException("RX USB/LSB readback required; FM pitch cannot be applied to RF.");
        var earliest = DateTimeOffset.FromUnixTimeMilliseconds(before.RxReadbackUtcMilliseconds).UtcDateTime;
        var observation = await WaitSstvObservationAsync(earliest, delay, null, token);
        var after = await client.ReadRadioAsync(token);
        var coordinate = SstvRfTuneGeometry.FromReadbacks(observation, delay, before, after);
        var current = await client.TrackingAsync(token);
        token.ThrowIfCancellationRequested();
        if (receiveSession.FrequencyObservation?.Session != observation.Session ||
            current.JobId != job.JobId || current.Running != job.Running || !Equals(current.ActiveRadioLink, job.ActiveRadioLink))
            throw new InvalidOperationException("RX source or tracking job changed.");
        if (!job.Running)
        {
            var result = await client.SetRadioAsync(DeviceOperation.DeviceRxFrequency, (long)Math.Round(coordinate.Rf), "", token);
            return $"RX readback {result.RxFrequencyHz:N0} Hz; verify next sync.";
        }
        if (job.ActiveRadioLink is null || job.CelestialTarget.Length != 0)
            throw new InvalidOperationException("SSTV RIT requires a satellite link.");
        await client.TuneTrackingAsync(new TrackingJobTune { JobId = job.JobId, RxSampleRfHz = coordinate.Rf,
            RxSampleUtcMilliseconds = coordinate.UtcMs, ExpectedRxLink = job.ActiveRadioLink }, token);
        return "RX RIT requested; verify next sync. No TX changes.";
    }

    private async Task<string> TuneLocalSstvAsync(double delay, CancellationToken token)
    {
        var frequency = ctx?.FrequencyControl ?? throw new InvalidOperationException("No local receiver.");
        var now = DateTime.UtcNow;
        var anchor = (Utc: now, ModelRf: frequency.GetAfcModelRfAt(now));
        IcomScopeHardwareFilter? filter = null;
        void Survey() { filter = ctx?.CatControl.Rx?.RequestCwReceiveFilter() ?? filter; }
        var observation = await WaitSstvObservationAsync(now, delay, Survey, token);
        await Task.Delay(350, token);
        if (receiveSession.FrequencyObservation?.Session != observation.Session)
            throw new InvalidOperationException("RX source changed.");
        DateTime sample = observation.SampleUtc.AddMilliseconds(-delay);
        int side = observation.IfModulation switch
        {
            SstvIfModulation.Ssb => 1, SstvIfModulation.Lsb => -1, SstvIfModulation.Fm => 0,
            _ => filter != null && filter.IsFresh(sample) ? SstvRfTuneGeometry.Side(filter.ModeName) : 0
        };
        if (observation.IfModulation == null && (filter == null ||
            !frequency.AfcCatTimeline.TryWindowReadback(filter.CapturedUtc, .5, out long catHz, out double uncertainty) ||
            Math.Abs(catHz - filter.DialHz) > Math.Max(3, uncertainty))) side = 0;
        if (!frequency.TryTuneSstvReference(observation.RawOffsetHz, side, sample, anchor, out string feedback))
            throw new InvalidOperationException(feedback);
        return feedback;
    }
}
