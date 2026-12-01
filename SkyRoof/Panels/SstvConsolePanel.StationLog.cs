using Grpc.Core;
using SkyRoof.Remote.Ipc;
using SkyRoof.SSTV;

namespace SkyRoof;

public sealed partial class SstvConsolePanel
{
    private bool stationLogBusy;
    private QsoRecord? pendingStationQso;
    private readonly TextBox stationBand = new() { Width = 60, PlaceholderText = "Band" };

    private async Task SaveStationQsoAsync()
    {
        if (station is not { } client || stationLogBusy) return;
        stationLogBusy = true;
        try
        {
            var radio = stationRadio ?? await client.ReadRadioAsync(stationLifetime.Token);
            stationRadio = radio;
            if (closed) return;
            string satellite = stationSatellite.Text.Trim();
            string band = stationBand.Text.Trim();
            if (band.Length == 0) band = RemoteDesktop.RemoteSstvQso.BandFor(radio.TxFrequencyHz);
            var qso = new QsoRecord
            {
                Id = Guid.NewGuid().ToString("N"), UtcMilliseconds = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Call = qsoCall.Text.Trim().ToUpperInvariant(), StationCall = myCallInput.Text.Trim().ToUpperInvariant(),
                MyGrid = stationGrid.Text.Trim(), Band = band, Mode = "SSTV", Satellite = satellite,
                Propagation = satellite.Length > 0 ? "SAT" : "",
                TxHz = radio.TxFrequencyHz, RxHz = radio.RxFrequencyHz, Sent = txRstSent.Text.Trim(),
                Received = txRstReceived.Text.Trim(), Name = txContactName.Text.Trim(), Notes = qsoNotes.Text.Trim()
            };
            qso.ExtraAdifFields["APP_SKYROOF_SSTV_MODE"] = lastReceivedMode ?? (modeBox.SelectedItem as SstvTxModeProfile)?.Name ?? "SSTV";
            if (rxPicture.Tag is string picture && picture.Length > 0)
                qso.ExtraAdifFields["APP_SKYROOF_SSTV_PICTURE"] = Path.GetFileName(picture);
            if (!string.IsNullOrWhiteSpace(txContactQth.Text))
                qso.ExtraAdifFields["QTH"] = txContactQth.Text.Trim();
            if (pendingStationQso is { } previous)
            {
                var retry = qso.Clone();
                retry.Id = previous.Id;
                retry.UtcMilliseconds = previous.UtcMilliseconds;
                if (retry.Equals(previous)) qso = retry;
            }
            pendingStationQso = qso;
            await client.SaveQsoAsync(qso, stationLifetime.Token);
            pendingStationQso = null;
            if (!closed)
            {
                qsoCall.Clear();
                qsoNotes.Clear();
                stationQsoStatus.Text = "Station QSO saved";
            }
        }
        catch (Exception error) when (error is RpcException or IOException or OperationCanceledException or ArgumentException)
        { if (!closed) stationQsoStatus.Text = error.Message; }
        finally { stationLogBusy = false; }
        if (!closed) await ReloadStationQsoAsync();
    }

    private async Task ReloadStationQsoAsync()
    {
        if (stationLogBusy || station is null) return;
        stationLogBusy = true;
        try
        {
            var rows = await ReadStationSstvAsync(256, stationLifetime.Token);
            if (closed) return;
            qsoList.BeginUpdate();
            try
            {
                qsoList.Items.Clear();
                foreach (var row in rows)
                    qsoList.Items.Add(new QsoEntry(RemoteDesktop.RemoteSstvQso.ToImageRecord(row)));
            }
            finally { qsoList.EndUpdate(); }
        }
        catch (Exception error) when (error is RpcException or IOException or OperationCanceledException)
        { if (!closed) stationQsoStatus.Text = error.Message; }
        finally { stationLogBusy = false; }
    }

    private async Task<List<QsoRecord>> ReadStationSstvAsync(int maximum, CancellationToken token)
    {
        var client = station ?? throw new InvalidOperationException("Station logbook not connected.");
        var result = new List<QsoRecord>();
        string cursor = "";
        do
        {
            var page = await client.SearchQsoAsync(new QsoSearch { Limit = 256, BeforeId = cursor }, token);
            result.AddRange(page.Records.Where(q => q.Mode == "SSTV").Take(maximum - result.Count));
            cursor = page.NextBeforeId;
        } while (cursor.Length > 0 && result.Count < maximum);
        return result;
    }

    private async Task ExportStationQsoAsync()
    {
        if (stationLogBusy) return;
        using var save = new SaveFileDialog { Filter = "ADIF|*.adi", FileName = $"SSTV_{DateTime.UtcNow:yyyyMMdd}.adi" };
        if (save.ShowDialog(this) != DialogResult.OK) return;
        stationLogBusy = true;
        try
        {
            var rows = await ReadStationSstvAsync(100000, stationLifetime.Token);
            await File.WriteAllTextAsync(save.FileName, RemoteDesktop.RemoteSstvQso.ExportAdif(rows),
                new System.Text.UTF8Encoding(false), stationLifetime.Token);
            if (!closed) stationQsoStatus.Text = $"Exported {rows.Count} Station SSTV QSOs";
        }
        catch (Exception error) when (error is RpcException or IOException or OperationCanceledException or UnauthorizedAccessException)
        { if (!closed) stationQsoStatus.Text = error.Message; }
        finally { stationLogBusy = false; }
    }
}
