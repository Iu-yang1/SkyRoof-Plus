using SkyRoof.Remote.Ipc;
using SkyRoof.SSTV;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class RemoteSstvTransmitSession
{
    private async Task<TimedTxReceipt> AwaitProgressAsync(Task<TimedTxReceipt> sending, string jobId,
        SstvTransmitSession.RasterProgress? raster, Action<string>? status, CancellationToken token)
    {
        while (!sending.IsCompleted)
        {
            if (await Task.WhenAny(sending, Task.Delay(500, token)) == sending) break;
            if (token.IsCancellationRequested) break;
            try
            {
                var progress = await client.ReadTimedTxProgressAsync(jobId, token);
                if (progress.State == "preparing") { status?.Invoke("Station preparing sealed waveform"); continue; }
                double seconds = progress.ProcessedSourceSamples / 48000.0;
                string label = progress.PlaybackBackend == "station-wasapi" ? "rendered AF" : "submitted LAN AF";
                string detail = $"Station {progress.State} · {seconds:F1}/{progress.SourceSamples / 48000.0:F1}s {label}";
                status?.Invoke(raster is { } scan
                    ? $"{detail} · {SstvRasterTiming.RenderedRows(scan.Mode, seconds, scan.Options)}/{scan.Mode.Height} rows"
                    : detail);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Grpc.Core.RpcException)
            { /* Progress is optional; the original TX RPC remains authoritative. */ }
        }
        return await sending;
    }

}
