using Google.Protobuf;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcForm
{
    private async Task DecodeQ65SeriesAsync()
    {
        if (replaySource is not null) return;
        var config = JsonParser.Default.Parse<Q65RxConfiguration>(q65Config.Text);
        config.Submode = q65Submode.Text.Trim().ToUpperInvariant();
        if (config.Submode.Length < 2 || !int.TryParse(config.Submode[..^1], out int seconds) ||
            seconds is not (15 or 30 or 60 or 120 or 300))
            throw new InvalidDataException("Choose a valid Q65 submode.");
        string path = SelectedRecording();
        double offset = (double)offlineOffset.Value;
        int count = (int)offlineCycles.Value, stride = offlineSameParity.Checked ? 2 : 1;
        int channel = offlineRight.Checked ? 1 : 0;
        using var source = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        replaySource = source;
        offlineResults.Clear();
        try
        {
            using var call = client.DecodeOfflineQ65(source.Token);
            for (int i = 0; i < count; i++)
            {
                double start = offset + i * (double)stride * seconds;
                var pcm = await Task.Run(() => ReadAfWindow(path, start, channel, seconds * 48000), source.Token);
                await call.RequestStream.WriteAsync(new OfflineQ65Slot
                {
                    PeriodIndex = i * (long)stride, Pcm16 = ByteString.CopyFrom(pcm), Config = config
                }, source.Token);
                if (!await call.ResponseStream.MoveNext(source.Token))
                    throw new EndOfStreamException("DSP ended Q65 series before returning the slot.");
                if (IsDisposed) return;
                var result = call.ResponseStream.Current;
                offlineResults.AppendText($"Slot {result.PeriodIndex} · WAV +{start:F3}s · {result.Rows.Count} decodes\r\n");
                foreach (var row in result.Rows)
                    offlineResults.AppendText($"{row.SnrDb:F1} dB · {row.FrequencyHz:F1} Hz · {row.Text}\r\n");
            }
            await call.RequestStream.CompleteAsync();
            if (await call.ResponseStream.MoveNext(source.Token))
                throw new InvalidDataException("Unexpected extra Q65 result.");
        }
        finally { replaySource = null; }
    }
}
