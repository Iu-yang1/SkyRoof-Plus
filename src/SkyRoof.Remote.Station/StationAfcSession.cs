using SkyRoof.AFC;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

internal sealed class StationAfcSession
{
    internal string Id { get; } = Guid.NewGuid().ToString("N");
    internal string JobId => config.JobId;
    private readonly AfcOpenRequest config;
    private readonly AfcController controller = new();
    private readonly AfcCatTimeline timeline = new();
    private readonly AfcSignalMode mode;
    private readonly AfcControlMode control;
    private readonly StationAfcPolarityProbe? probe;
    private double? center;
    private DateTime lastContact = DateTime.UtcNow;
    private bool ptt, duplex;
    private string rxMode = "";
    private double lastApplied;
    private double predictedIf = double.NaN, receiverCoordinate=double.NaN;
    private long receiverCoordinateUtcMs;
    private double previousModelHz=double.NaN,coordinateRate,predictionRate;
    private DateTime previousModelUtc;
    private long minimumGeneration = -1, observedGeneration = -1;
    internal bool Expired(DateTime now) => now - lastContact > TimeSpan.FromSeconds(8);

    internal StationAfcSession(AfcOpenRequest input)
    {
        config = input.Clone();
        if (!Enum.TryParse(input.Mode, true, out mode) || !Enum.IsDefined(mode) || mode==AfcSignalMode.FT4 ||
            !Enum.TryParse(input.Control, true, out control) || control is not (AfcControlMode.Assist or AfcControlMode.Auto) ||
            input.Sign is < -1 or > 1 || !double.IsFinite(input.MaxCorrectionHz) || input.MaxCorrectionHz <= 0 ||
            !double.IsFinite(input.FmDeadbandHz) || input.FmDeadbandHz <= 0 ||
            !double.IsFinite(input.ToneDeadbandHz) || input.ToneDeadbandHz <= 0 ||
            (input.HasCenterHz && !double.IsFinite(input.CenterHz)))
            throw new ArgumentException("Invalid RX AFC control profile. Supported modes: FM, CW, SSB; FT4 uses TX own-echo calibration.");
        // Speech-relative observations cannot validate an absolute carrier probe.
        if (control == AfcControlMode.Auto && input.AutoCalibrate && input.Sign == 0 &&
            !(mode == AfcSignalMode.SSB && input.SsbRelative))
            probe = new StationAfcPolarityProbe(input.MaxCorrectionHz, DateTime.UtcNow);
        center = input.HasCenterHz ? input.CenterHz : null;
        controller.Configure(mode, control);
        controller.ConfigureSignalLoss(input.GentleRelease ? AfcSignalLossPolicy.GentleRelease : AfcSignalLossPolicy.HoldLast);
        if (input.HasCenterHz) controller.CenterOn(input.CenterHz);
        else controller.LockHere();
    }

    internal AfcSessionStatus Update(AfcMeasurement? measurement, AfcTargetChange? target, DateTime now, double modelRfHz = double.NaN)
    {
        lastContact = now;
        if (target is not null) Retarget(target);
        if (measurement is not null) Observe(measurement, now, modelRfHz);
        // Fast-only measurements do not advance the confirmed watchdog.
        // Apply() remains the normal periodic station CAT/watchdog owner.
        if(measurement is null||measurement.BurstKind==0||target is not null)
        {
            probe?.Tick(now);
            controller.Tick(now, ptt);
        }
        return Status();
    }

    private void Retarget(AfcTargetChange target)
    {
        if (target.Generation < 0 || (target.HasCenterHz && !double.IsFinite(target.CenterHz)))
            throw new ArgumentException("Invalid AFC target generation or center.");
        if (target.Generation == minimumGeneration) return;
        if (target.Generation <= observedGeneration || target.Generation < minimumGeneration)
            throw new ArgumentException("Stale AFC target generation.");
        minimumGeneration = target.Generation;
        center = target.HasCenterHz ? target.CenterHz : null;
        predictedIf = receiverCoordinate = double.NaN;
        receiverCoordinateUtcMs=0;
        previousModelHz=double.NaN;previousModelUtc=default;coordinateRate=predictionRate=0;
        probe?.Restart(DateTime.UtcNow);
        controller.OnUserTune();
        if (target.HasCenterHz) controller.CenterOn(target.CenterHz);
        else controller.LockHere();
    }

    private void Observe(AfcMeasurement measurement, DateTime now, double modelRfHz)
    {
        if (measurement.Generation < Math.Max(minimumGeneration, observedGeneration)) return;
        var utc = DateTimeOffset.FromUnixTimeMilliseconds(measurement.SampleUtcMilliseconds).UtcDateTime;
        if (utc > now.AddMilliseconds(250) || utc < now.AddSeconds(-2)) return;
        observedGeneration = measurement.Generation;
        bool aligned = timeline.TryWindowReadback(utc, measurement.WindowSeconds, out long frequency, out double catUncertainty);
        bool attributed = timeline.TryAttributedReadbackAt(utc, AfcCatWriteSource.Afc, out _);
        int nominal = rxMode.Length == 0 ? 0 : rxMode.StartsWith("LSB", StringComparison.OrdinalIgnoreCase) ? -1 : 1;
        var observation = AfcMeasurementCodec.Decode(mode,measurement);
        if(observation.BurstKind!=AfcBurstKind.None&&observation.WindowEndUtc!=default&&
           now-observation.WindowEndUtc>TimeSpan.FromMilliseconds(250))return;
        if (probe is { Verified: false } calibration)
        {
            if(observation.BurstKind!=AfcBurstKind.None)return;
            bool verified = calibration.Observe(observation, aligned && duplex && !ptt);
            if (!verified) return;
            controller.OnUserTune();
            if (center is double value) controller.CenterOn(value);
            else controller.LockHere();
        }
        controller.Observe(observation, new AfcObservationContext(frequency, probe?.Sign ?? config.Sign, config.MaxCorrectionHz,
            config.FmDeadbandHz, config.ToneDeadbandHz, ptt, aligned, attributed, !aligned || !duplex, nominal, UseRfResidual: true, ModelRfHz: modelRfHz, CatUncertaintyHz: catUncertainty, AllowSsbRelative: config.SsbRelative));
    }

    internal void Apply(TrackingSnapshot prediction, DateTime now)
    {
        probe?.Tick(now);
        controller.Tick(now, ptt);
        bool calibrating = probe is { Verified: false };
        double correction = prediction.RxHz > 0
            ? (probe is { Verified: false } calibration ? calibration.Bias : controller.GetRxCorrectionAt(now,timeline.EstimatedLatencySeconds,ptt)) : 0;
        if (ptt) correction = lastApplied;
        if (!duplex) correction = 0;
        if (prediction.RxHz <= 0) correction = 0;
        long target = checked(prediction.RxHz + (long)Math.Round(correction));
        if (target <= 0) return;
        prediction.RxHz = target;
        prediction.AfcCorrectionHz = correction;
        prediction.AfcHoldCorrectionHz = (long)Math.Round(lastApplied);
        timeline.RecordRequest(target, now, calibrating ? AfcCatWriteSource.Calibration : correction != lastApplied ? AfcCatWriteSource.Afc : AfcCatWriteSource.SatelliteModel);
    }

    internal void Readback(TrackingSnapshot snapshot,double modelRfHz=double.NaN)
    {
        if (!snapshot.CatApplied || snapshot.CatReadbackUtcMilliseconds <= 0) return;
        ptt = snapshot.ActualPtt;
        duplex = snapshot.SupportsDuplexFrequencies;
        rxMode = snapshot.ActualRxMode;
        var utc = DateTimeOffset.FromUnixTimeMilliseconds(snapshot.CatReadbackUtcMilliseconds).UtcDateTime;
        timeline.RecordReadback(snapshot.ActualRxHz, utc);
        double nominal=double.IsFinite(modelRfHz)?modelRfHz:
            snapshot.RxHz-(long)Math.Round(snapshot.AfcCorrectionHz);
        predictedIf = controller.PredictIfAt(utc, snapshot.ActualRxHz, nominal);
        var state=controller.Snapshot;
        int sign=state.MappingSign is 1 or -1?state.MappingSign:
            config.Sign is 1 or -1?config.Sign:rxMode.StartsWith("LSB",StringComparison.OrdinalIgnoreCase)?-1:1;
        double dt=(utc-previousModelUtc).TotalSeconds;
        if(double.IsFinite(previousModelHz)&&dt>0&&dt<=2)coordinateRate=sign*(nominal-previousModelHz)/dt;
        else if(dt!=0)coordinateRate=0;
        previousModelUtc=utc;previousModelHz=nominal;
        predictionRate=coordinateRate+sign*state.ResidualRateHzPerSecond;
        receiverCoordinate=controller.ReceiverIfCoordinate(snapshot.ActualRxHz,nominal,sign);
        receiverCoordinateUtcMs=snapshot.CatReadbackUtcMilliseconds;
        long applied=snapshot.ActualRxHz-(snapshot.RxHz-(long)Math.Round(snapshot.AfcCorrectionHz));
        probe?.Readback(duplex, ptt, rxMode, applied, utc);
        if (applied == (long)Math.Round(snapshot.AfcCorrectionHz) || applied == snapshot.AfcHoldCorrectionHz)
            lastApplied = applied;
    }

    internal AfcSessionStatus Status()
    {
        var current = controller.Snapshot;
        var status = new AfcSessionStatus { SessionId = Id, JobId = JobId, State = current.State.ToString(),
            Detail = probe is { Verified: false } calibration ? "RX polarity calibration: " + calibration.State : current.Detail,
            CalibrationState = probe?.State ?? "Disabled", ObservedHz = current.ObservedIfOffsetHz,
            CorrectionHz = probe is { Verified: false } ? lastApplied : current.CorrectionHz,
            ErrorHz = current.ErrorHz, Confidence = current.Confidence, Sign = probe?.Sign ?? current.MappingSign, Stage = current.Stage.ToString(),
            ResidualRateHzPerSecond = current.ResidualRateHzPerSecond };
        if (double.IsFinite(current.ResidualSigmaHz)) status.ResidualSigmaHz = current.ResidualSigmaHz;
        if (double.IsFinite(predictedIf) && current.State is AfcLockState.Locked or AfcLockState.Coasting)
            status.PredictedIfHz = predictedIf;
        if(double.IsFinite(receiverCoordinate))
        {
            status.ReceiverIfCoordinateHz=receiverCoordinate;
            status.ReceiverIfCoordinateUtcMs=receiverCoordinateUtcMs;
            status.ReceiverIfCoordinateRateHzPerSecond=coordinateRate;
            status.PredictedIfRateHzPerSecond=predictionRate;
        }
        return status;
    }
}
