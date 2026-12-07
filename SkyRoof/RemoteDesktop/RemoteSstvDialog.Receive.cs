using Grpc.Core;
using SkyRoof.Remote.Ipc;
using SkyRoof.SSTV;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class RemoteSstvDialog
{
    private async Task ReceiveAsync()
    {
        if (rx is not null) return;
        using var source = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        rx = source;
        try
        {
            while (!source.IsCancellationRequested)
            {
                var input = new RemoteSstvAfInput();
                try
                {
                    using var stream = client.Subscribe(StationSignalKind.StationSignalRxAudio, source.Token);
                    status.Text = "Receiving station PCM";
                    while (await stream.ResponseStream.MoveNext(source.Token))
                    {
                        var frame = stream.ResponseStream.Current;
                        var (reset, samples) = input.Decode(frame);
                        if (reset) receiver.StartExternalAf();
                        await receiver.FeedExternalAfAsync(samples, source.Token, frame.HasSampleEndUtcMilliseconds ?
                            DateTimeOffset.FromUnixTimeMilliseconds(frame.SampleEndUtcMilliseconds).UtcDateTime : default);
                    }
                }
                catch (RpcException ex) when (ex.StatusCode == StatusCode.Unavailable)
                { if (!IsDisposed) status.Text = "Station audio disconnected; resynchronizing"; }
                receiver.Stop();
                await Task.Delay(350, source.Token);
            }
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        catch (RpcException ex) when (source.IsCancellationRequested && ex.StatusCode == StatusCode.Cancelled) { }
        finally
        {
            if (!IsDisposed) receiver.Stop();
            rx = null;
        }
    }

    private Task StopRxAsync()
    {
        rx?.Cancel();
        return Task.CompletedTask;
    }

    private Task ManualAsync()
    {
        if (!receiver.IsRunning) throw new InvalidOperationException("Start RX first.");
        if (modes.SelectedItem is SstvTxModeProfile mode) receiver.ManualStart(mode);
        return Task.CompletedTask;
    }

    private Task SaveAsync()
    {
        if (image.Image is null) throw new InvalidOperationException("No received image.");
        using var dialog = new SaveFileDialog { Filter = "PNG|*.png", FileName = "SSTV-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + ".png" };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            image.Image.Save(dialog.FileName, System.Drawing.Imaging.ImageFormat.Png);
        return Task.CompletedTask;
    }
}
