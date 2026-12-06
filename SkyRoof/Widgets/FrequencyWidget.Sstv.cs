using System;

namespace SkyRoof;

public partial class FrequencyWidget
{
    internal bool TryTuneSstvReference(double rawOffsetHz, int side, DateTime sampleUtc,
        (DateTime Utc, double ModelRf) anchor, out string feedback)
    {
        feedback = "No coherent USB/LSB CAT/IF reference for SSTV sync; FM audio pitch is not RF offset.";
        if (side is not (1 or -1) || IsAfcTransmitting || CwEchoMeasuring || afcCalibrationActive ||
            !double.IsFinite(rawOffsetHz) || (DateTime.UtcNow - sampleUtc).TotalSeconds is < 0 or > 15 ||
            !AfcCatTimeline.TryWindowReadback(sampleUtc, .1, out _, out double uncertainty) ||
            uncertainty > Math.Max(5, Math.Abs(rawOffsetHz)*.25)) return false;
        double replayed = GetAfcModelRfAt(anchor.Utc);
        double receiverRf = GetAfcReadbackAt(sampleUtc);
        double sampleModel = GetAfcModelRfAt(sampleUtc);
        double delta = receiverRf + side * rawOffsetHz - sampleModel;
        if (!double.IsFinite(anchor.ModelRf) || !double.IsFinite(replayed) ||
            Math.Abs(replayed - anchor.ModelRf) > .5 || !double.IsFinite(delta)) return false;
        if (Math.Abs(delta) < .5 && Math.Abs(AfcRxOffset) < .5)
        {
            feedback = "SSTV RX already centered.";
            return true;
        }
        if (!TuneDownlinkToFrequency(RadioLink.CorrectedDownlinkFrequency + delta, true, false, resetRxAfc: true))
            return false;
        feedback = $"SSTV RX RIT requested {delta:+0.0;-0.0;0.0} Hz; verify next sync.";
        return true;
    }
}
