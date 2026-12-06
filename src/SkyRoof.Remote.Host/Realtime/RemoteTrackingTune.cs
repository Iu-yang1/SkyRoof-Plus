using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

public sealed record RemoteTrackingTune
{
    public string JobId { get; init; } = "";
    public double? TransponderOffsetHz { get; init; }
    public double? RitHz { get; init; }
    public double? XitHz { get; init; }
    public double? DownlinkManualHz { get; init; }
    public double? UplinkManualHz { get; init; }
    public long? DownlinkBaseOffsetHz { get; init; }
    public long? UplinkBaseOffsetHz { get; init; }
    public long? EchoCalibrationHz { get; init; }
    public string? CalibrationKey { get; init; }
    public bool? TxAfcEnabled { get; init; }
    public double? CwSampleRfHz { get; init; }
    public long? CwSampleUtcMilliseconds { get; init; }
    public RemoteRadioLink? ExpectedCwLink { get; init; }
    public double? RxSampleRfHz { get; init; }
    public long? RxSampleUtcMilliseconds { get; init; }
    public RemoteRadioLink? ExpectedRxLink { get; init; }

    internal TrackingJobTune ToIpc()
    {
        var input = new TrackingJobTune { JobId = JobId };
        if (TransponderOffsetHz is { } position) input.TransponderOffsetHz = position;
        if (RitHz is { } rit) input.RitHz = rit;
        if (XitHz is { } xit) input.XitHz = xit;
        if (DownlinkManualHz is { } rx) input.DownlinkManualHz = rx;
        if (UplinkManualHz is { } tx) input.UplinkManualHz = tx;
        if (DownlinkBaseOffsetHz is { } rxBase) input.DownlinkBaseOffsetHz = rxBase;
        if (UplinkBaseOffsetHz is { } txBase) input.UplinkBaseOffsetHz = txBase;
        if (EchoCalibrationHz is long echo) input.EchoCalibrationHz = echo;
        if (CalibrationKey is string key) input.CalibrationKey = key;
        if (TxAfcEnabled is bool enabled) input.TxAfcEnabled = enabled;
        if (CwSampleRfHz is double cwRf) input.CwSampleRfHz = cwRf;
        if (CwSampleUtcMilliseconds is long cwUtc) input.CwSampleUtcMilliseconds = cwUtc;
        if (ExpectedCwLink is { } expected) input.ExpectedCwLink = expected.ToIpc();
        if (RxSampleRfHz is double rf) input.RxSampleRfHz = rf;
        if (RxSampleUtcMilliseconds is long utc) input.RxSampleUtcMilliseconds = utc;
        if (ExpectedRxLink is { } rxLink) input.ExpectedRxLink = rxLink.ToIpc();
        return input;
    }
}
