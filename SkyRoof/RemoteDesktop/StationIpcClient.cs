using Grpc.Net.Client;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcClient : IStationClient
{
    private readonly GrpcChannel channel;
    private readonly StationDevice.StationDeviceClient cat;
    private readonly DeviceRotator.DeviceRotatorClient rotator;
    private readonly StationTrackingJobs.StationTrackingJobsClient tracking;
    private readonly DspWaveform.DspWaveformClient dsp;
    private readonly StationSignals.StationSignalsClient signals;
    private readonly StationCatalog.StationCatalogClient catalog;
    private readonly StationTracking.StationTrackingClient predictor;
    private readonly string session;

    internal StationIpcClient(string pipe) : this(CreatePipeChannel(pipe), NewSession()) { }

    private static string NewSession() => "desktop-" + Guid.NewGuid().ToString("N");

    private static GrpcChannel CreatePipeChannel(string pipe)
    {
        var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (_, token) =>
            {
                var stream = LocalPipeClient.Create(pipe);
                try
                {
                    await stream.ConnectAsync(3000, token);
                    return stream;
                }
                catch
                {
                    await stream.DisposeAsync();
                    throw;
                }
            }
        };
        return GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions { HttpHandler = handler, MaxReceiveMessageSize = StationRpcLimits.MessageBytes, MaxSendMessageSize = StationRpcLimits.MessageBytes });
    }

    private StationIpcClient(GrpcChannel channel, string session)
    {
        this.channel = channel;
        this.session = session;
        cat = new(channel);
        rotator = new(channel);
        tracking = new(channel);
        dsp = new(channel);
        signals = new(channel);
        catalog = new(channel);
        predictor = new(channel);
    }

    public Task<StationRuntimeIdentity> IdentifyAsync(CancellationToken token) =>
        new StationRuntime.StationRuntimeClient(channel).IdentifyAsync(new(), deadline: DateTime.UtcNow.AddSeconds(5), cancellationToken: token).ResponseAsync;

    public Task<StationDiagnostics> DiagnoseAsync(CancellationToken token) =>
        new StationRuntime.StationRuntimeClient(channel).DiagnoseAsync(new(), deadline: DateTime.UtcNow.AddSeconds(8), cancellationToken: token).ResponseAsync;

    public Task<RadioParameterReply> ReadParameterAsync(RadioParameterRequest request, CancellationToken token) =>
        cat.ReadParameterAsync(request, deadline: DateTime.UtcNow.AddSeconds(8), cancellationToken: token).ResponseAsync;

    public Task<RadioParameterReply> WriteParameterAsync(RadioParameterRequest request, CancellationToken token) =>
        cat.WriteParameterAsync(request, deadline: DateTime.UtcNow.AddSeconds(8), cancellationToken: token).ResponseAsync;

    public Task<DeviceSnapshot> ReadRadioAsync(CancellationToken token) =>
        cat.ReadbackAsync(new(), deadline: DateTime.UtcNow.AddSeconds(5), cancellationToken: token).ResponseAsync;

    public Task<DeviceSnapshot> SetRadioAsync(DeviceOperation operation, long frequency, string mode, CancellationToken token) =>
        cat.ExecuteAsync(new DeviceCommand
        {
            TransactionId = Guid.NewGuid().ToString("N"), SessionId = session,
            Operation = operation, FrequencyHz = frequency, Mode = mode
        }, deadline: DateTime.UtcNow.AddSeconds(8), cancellationToken: token).ResponseAsync;

    public Task<Rc3040sManagementReply> ManageRc3040sAsync(Rc3040sManagementRequest request, CancellationToken token) =>
        rotator.ManageRc3040sAsync(request, deadline: DateTime.UtcNow.AddSeconds(60), cancellationToken: token).ResponseAsync;

    public Task<RotatorPosition> ReadRotatorAsync(CancellationToken token) =>
        rotator.ReadAsync(new(), deadline: DateTime.UtcNow.AddSeconds(5), cancellationToken: token).ResponseAsync;

    public Task<RotatorPosition> PointAsync(double az, double el, CancellationToken token) =>
        rotator.PointAsync(new() { AzimuthDegrees = az, ElevationDegrees = el },
            deadline: DateTime.UtcNow.AddSeconds(8), cancellationToken: token).ResponseAsync;

    public Task<RotatorPosition> StopAsync(CancellationToken token) =>
        rotator.StopAsync(new(), deadline: DateTime.UtcNow.AddSeconds(35), cancellationToken: token).ResponseAsync;

    public Task<TrackingJobStatus> TrackingAsync(CancellationToken token) =>
        tracking.StatusAsync(new(), deadline: DateTime.UtcNow.AddSeconds(5), cancellationToken: token).ResponseAsync;

    public Task<DeviceSnapshot> SetDualWatchAsync(bool enabled, CancellationToken token) =>
        cat.ExecuteAsync(new DeviceCommand { Operation = DeviceOperation.DeviceSetDualwatch,
            TransactionId = Guid.NewGuid().ToString("N"), SessionId = session, DualwatchEnabled = enabled },
            deadline: DateTime.UtcNow.AddSeconds(8), cancellationToken: token).ResponseAsync;

    public Task<DeviceSnapshot> SetCtcssAsync(int tenthsHz, CancellationToken token) =>
        cat.ExecuteAsync(new DeviceCommand { Operation = DeviceOperation.DeviceSetCtcss,
            TransactionId = Guid.NewGuid().ToString("N"), SessionId = session, CtcssTenthsHz = tenthsHz },
            deadline: DateTime.UtcNow.AddSeconds(8), cancellationToken: token).ResponseAsync;

    public void Dispose() => channel.Dispose();
}
