using System.Globalization;
using System.Net.Sockets;
using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Device;

public sealed partial class RotatorService : DeviceRotator.DeviceRotatorBase, IAsyncDisposable
{
    private readonly RigctldLink? _link;
    private readonly Rc3040sMotorLink? _native;
    private readonly string? _nativeHost;
    private readonly Rc3040sCalibration _calibration;
    private readonly RigctldLink? _stopLink;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _feedbackSync = new();
    private readonly double _minAz, _maxAz, _minEl, _maxEl;
    private RotatorPosition? _lastReadback;
    private long _motionRevision;
    private readonly bool _settledPark = string.Equals(Environment.GetEnvironmentVariable("SKYROOF_ROTATOR_PARK_PROFILE"),
        "rc3040s-settled", StringComparison.OrdinalIgnoreCase);

    public RotatorService()
    {
        static double Limit(string name, double fallback) =>
            double.TryParse(Environment.GetEnvironmentVariable(name),
                NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                ? value : fallback;
        _minAz = Limit("SKYROOF_ROTATOR_AZ_MIN", 0);
        _maxAz = Limit("SKYROOF_ROTATOR_AZ_MAX", 450);
        _minEl = Limit("SKYROOF_ROTATOR_EL_MIN", 0);
        _maxEl = Limit("SKYROOF_ROTATOR_EL_MAX", 180);
        if (_minAz >= _maxAz || _minEl >= _maxEl ||
            !double.IsFinite(_minAz + _maxAz + _minEl + _maxEl))
            throw new ArgumentException("Invalid rotator mechanical limits.");

        var host = Environment.GetEnvironmentVariable("SKYROOF_ROTATOR_HOST");
        if (!string.IsNullOrWhiteSpace(host))
        {
            bool native = string.Equals(Environment.GetEnvironmentVariable("SKYROOF_ROTATOR_DIALECT"),
                "rc3040s-lan", StringComparison.OrdinalIgnoreCase);
            var port = int.TryParse(Environment.GetEnvironmentVariable("SKYROOF_ROTATOR_PORT"),
                out var configured) ? configured : native ? 60020 : 4533;
            if (native)
            {
                if (_minAz < 0 || _maxAz > 450 || _minEl < 0 || _maxEl > 180)
                    throw new ArgumentException("RC-3040S limits must fit the native GS-232 travel.");
                _calibration = Rc3040sCalibration.FromEnvironment();
                _minAz = Math.Max(_minAz, _calibration.Azimuth);
                _maxAz = Math.Min(_maxAz, 450 + _calibration.Azimuth);
                _minEl = Math.Max(_minEl, _calibration.Elevation);
                _maxEl = Math.Min(_maxEl, 180 + _calibration.Elevation);
                if (!_calibration.HasReachableTravel(_minAz, _maxAz, _minEl, _maxEl))
                    throw new ArgumentException("Calibrated RC-3040S travel has no usable interval.");
                _nativeHost = host;
                _native = new Rc3040sMotorLink(host, port);
                if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SKYROOF_ROTATOR_PARK_PROFILE")))
                    _settledPark = true;
                return;
            }
            _link = new RigctldLink(host, port);
            // Hamlib rotctld supports multiple clients. STOP must not sit behind
            // an ordinary position read timeout on the station's primary link.
            _stopLink = new RigctldLink(host, port);
        }
    }

    public override Task<RotatorPosition> Read(RotatorRead request, ServerCallContext context) =>
        ExecuteAsync(null, context.CancellationToken);

    public override async Task<RotatorPosition> Stop(RotatorRead request, ServerCallContext context)
    {
        Interlocked.Increment(ref _motionRevision);
        await SendStopAsync(context.CancellationToken);
        lock (_feedbackSync)
        {
            return new RotatorPosition
            {
                AzimuthDegrees = _lastReadback?.AzimuthDegrees ?? 0,
                ElevationDegrees = _lastReadback?.ElevationDegrees ?? 0,
                HasPosition = _lastReadback is not null,
                ReadbackFresh = false,
                StopTransmitted = true
            };
        }
    }

    private async Task SendStopAsync(CancellationToken token)
    {
        if (_native is { } native)
        {
            try { await native.StopAsync(token); }
            catch (Exception error) when (error is IOException or SocketException or OperationCanceledException)
            { throw new RpcException(new Status(StatusCode.Unavailable, "Native rotator STOP unconfirmed: " + error.Message)); }
            return;
        }
        var primary = _link ?? throw new RpcException(
            new Status(StatusCode.FailedPrecondition, "Rotator endpoint not configured."));
        try
        {
            // Independent TCP session preempts blocked primary readback.
            await (_stopLink ?? primary).WriteAsync("S", token);
        }
        catch (Exception first) when (first is IOException or SocketException or OperationCanceledException
            && !token.IsCancellationRequested)
        {
            // Some rotctld-compatible implementations admit only one client.
            // Retain the serial primary STOP fallback rather than locking the user out.
            try { await primary.WriteAsync("S", token); }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
            {
                throw new RpcException(new Status(StatusCode.Unavailable,
                    "Rotator STOP command unconfirmed: " + ex.Message));
            }
        }
    }

    public override Task<RotatorPosition> Point(RotatorPoint request, ServerCallContext context)
    {
        if (request.OptimizeTracking)
            return PointOptimizedAsync(request, context.CancellationToken);
        ValidatePoint(request);
        var revision = Interlocked.Increment(ref _motionRevision);
        return ExecuteAsync(FormatPoint(request), context.CancellationToken, revision);
    }

    private void ValidatePoint(RotatorPoint request)
    {
        if (!double.IsFinite(request.AzimuthDegrees) ||
            !double.IsFinite(request.ElevationDegrees) ||
            request.AzimuthDegrees < _minAz || request.AzimuthDegrees > _maxAz ||
            request.ElevationDegrees < _minEl || request.ElevationDegrees > _maxEl)
            throw new RpcException(new Status(StatusCode.InvalidArgument,
                "Bearing outside configured mechanical travel"));
    }

    private static string FormatPoint(RotatorPoint request) =>
        FormattableString.Invariant(
            $"P {request.AzimuthDegrees:F3} {request.ElevationDegrees:F3}");

    private async Task<RotatorPosition> ExecuteAsync(string? command, CancellationToken token,
        long? revision = null, Action<DateTime>? pointAcknowledged = null)
    {
        if (_link is null && _native is null)
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "Rotator endpoint not configured"));
        await _gate.WaitAsync(token);
        try
        {
            if (revision is not null && revision.Value != Volatile.Read(ref _motionRevision))
                throw new RpcException(new Status(StatusCode.Aborted, "Point superseded by STOP."));
            if (command is not null)
            {
                if (_native is { } native)
                    await SendNativePointAsync(native, command, revision, token);
                else if (_link is { } link) await link.WriteAsync(command, token);
                pointAcknowledged?.Invoke(DateTime.UtcNow);
            }
            var lines = (await ReadPositionWireAsync(token)).Split('\n');
            if (lines.Length != 2 ||
                !double.TryParse(lines[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var az) ||
                !double.TryParse(lines[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var el) ||
                !double.IsFinite(az) || !double.IsFinite(el))
                throw new IOException("Invalid rotctld position reply.");
            if (revision is not null && revision.Value != Volatile.Read(ref _motionRevision))
                throw new RpcException(new Status(StatusCode.Aborted, "Point superseded by STOP."));
            var position = new RotatorPosition
            {
                AzimuthDegrees = az, ElevationDegrees = el,
                HasPosition = true, ReadbackFresh = true
            };
            lock (_feedbackSync) _lastReadback = position;
            return position;
        }
        catch (Exception ex) when (ex is IOException or SocketException)
        {
            throw new RpcException(new Status(StatusCode.Unavailable, ex.Message));
        }
        finally { _gate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        if (_native is not null) await _native.DisposeAsync();
        if (_link is not null) await _link.DisposeAsync();
        if (_stopLink is not null) await _stopLink.DisposeAsync();
        _gate.Dispose();
    }
}
