namespace SkyRoof.Orbit.Contracts;

/// <summary>One-shot, signed RF calibration. The observation is in the
/// receiver's frequency coordinate, not a CAT dial delta.</summary>
public static class EchoCalibrationMath
{
    public const double DeadbandHz = 5;

    public static double Response(bool inverting, int rxAxisSign, double rangeFactor,
        bool uplinkDopplerEnabled)
    {
        if (rxAxisSign is not (1 or -1) || !double.IsFinite(rangeFactor))
            return double.NaN;
        double up = uplinkDopplerEnabled ? 1 + rangeFactor : 1;
        return (inverting ? -1 : 1) * rxAxisSign * up * (1 - rangeFactor) * (1 - rangeFactor);
    }

    public static bool TryUpdate(long previousHz, double residualHz, double response,
        out long nextHz)
    {
        nextHz = previousHz;
        if (!double.IsFinite(residualHz) || !double.IsFinite(response) ||
            Math.Abs(response) < 0.5 || Math.Abs(residualHz) < DeadbandHz)
            return false;
        double next = Math.Round(previousHz - residualHz / response);
        if (next < long.MinValue || next >= (double)long.MaxValue) return false;
        nextHz = (long)next;
        return nextHz != previousHz;
    }
}
