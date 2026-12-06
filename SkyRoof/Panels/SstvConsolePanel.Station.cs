using Grpc.Core;
using SkyRoof.Remote.Ipc;
using SkyRoof.RemoteDesktop;
using SkyRoof.SSTV;

namespace SkyRoof;

public sealed partial class SstvConsolePanel
{
    private readonly IStationClient? station;
    private readonly string initialCall;
    private readonly CancellationTokenSource stationLifetime = new();
    private CancellationTokenSource? stationRx;
    private DeviceSnapshot? stationRadio;
    private readonly TextBox stationGrid = new() { Width = 72, PlaceholderText = "My grid" };
    private readonly Label stationQsoStatus = new() { Dock = DockStyle.Bottom, Height = 36, AutoEllipsis = true };
    private readonly Label stationRadioStatus = new() { AutoSize = true };
    private readonly TextBox stationSatellite = new() { Width = 100, PlaceholderText = "Satellite" };

    private async Task RefreshStationRadioAsync(CancellationToken token)
    {
        if (transmitSession is not RemoteSstvTransmitSession transport) return;
        stationRadio = await transport.ReadRadioAsync(token);
        if (!closed)
        {
            stationRadioStatus.Text = $"TX {stationRadio.TxFrequencyHz:N0} / RX {stationRadio.RxFrequencyHz:N0} Hz · {(stationRadio.ActualPtt ? "PTT" : "RX")}";
            RefreshTxPreview();
        }
    }

    private async Task RefreshStationWorkspaceAsync()
    {
        try
        {
            await RefreshStationRadioAsync(stationLifetime.Token);
            if (!closed && !transmitSession.RequiresPttVerification && !transmitSession.IsSending)
                SetTxStatus("Sstv.StatusTxIdle");
        }
        catch (Exception error) when (error is RpcException or IOException or OperationCanceledException)
        { if (!closed) { txStatus.Text = error.Message; stationQsoStatus.Text = error.Message; } }
        if (!closed) await ReloadStationQsoAsync();
    }

    private async Task ToggleStationReceiveAsync()
    {
        if (stationRx is not null)
        {
            stationRx.Cancel();
            return;
        }
        if (station is not { } client || replayStop is not null) return;
        using var source = CancellationTokenSource.CreateLinkedTokenSource(stationLifetime.Token);
        stationRx = source;
        rxToggleButton.Text = UiLocalizationService.Get("Sstv.StopReceive");
        try
        {
            while (!source.IsCancellationRequested)
            {
                var input = new RemoteSstvAfInput();
                try
                {
                    using var stream = client.Subscribe(StationSignalKind.StationSignalRxAudio, source.Token);
                    if (!closed) SetRxStatus("Sstv.StatusRxWaiting");
                    while (await stream.ResponseStream.MoveNext(source.Token))
                    {
                        source.Token.ThrowIfCancellationRequested();
                        var frame = stream.ResponseStream.Current;
                        var (reset, samples) = input.Decode(frame);
                        if (reset) receiveSession.StartExternalAf();
                        await receiveSession.FeedExternalAfAsync(samples, source.Token, frame.HasSampleEndUtcMilliseconds ?
                            DateTimeOffset.FromUnixTimeMilliseconds(frame.SampleEndUtcMilliseconds).UtcDateTime : default);
                    }
                }
                catch (RpcException error) when (error.StatusCode == StatusCode.Unavailable)
                { if (!closed) rxStatus.Text = "Station AF disconnected; resynchronizing"; }
                if (!closed) receiveSession.Stop();
                await Task.Delay(350, source.Token);
            }
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested)
        { if (!closed) SetRxStatus("Sstv.StatusRxStopped"); }
        catch (RpcException error) when (error.StatusCode == StatusCode.Cancelled && source.IsCancellationRequested)
        { if (!closed) SetRxStatus("Sstv.StatusRxStopped"); }
        catch (Exception error) when (error is RpcException or IOException or InvalidOperationException)
        { if (!closed) rxStatus.Text = error.Message; }
        finally
        {
            stationRx = null;
            if (!closed)
            {
                receiveSession.Stop();
                rxToggleButton.Text = UiLocalizationService.Get("Sstv.StartReceive");
            }
        }
    }

    private Control CreateStationQsoControls()
    {
        var actions = Toolbar();
        actions.Height = 72;
        actions.WrapContents = true;
        actions.AutoScroll = true;
        actions.Controls.Add(stationGrid);
        actions.Controls.Add(stationSatellite);
        actions.Controls.Add(stationBand);
        var refresh = new Button { Text = "CAT / RX", AutoSize = true };
        refresh.Click += async (_, _) => await RefreshStationWorkspaceAsync();
        actions.Controls.Add(refresh);
        actions.Controls.Add(stationRadioStatus);
        stationGrid.TextChanged += (_, _) => RefreshTxPreview();
        stationSatellite.TextChanged += (_, _) => RefreshTxPreview();
        return actions;
    }
}
