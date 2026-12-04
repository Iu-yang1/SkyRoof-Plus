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

    // Command-17 leases freeze CAT TX while the orbit model continues moving.
    // An RF dial error has only the propagation/axis response, not the extra
    // nominal-uplink Doppler multiplier in Response().
    public static double RemoveFixedTxError(double residualHz, double rfErrorHz,
        double signedResponse, double rangeFactor)
    {
        double propagationResponse = Math.CopySign(
            (1 - rangeFactor) * (1 - rangeFactor), signedResponse);
        return residualHz - rfErrorHz * propagationResponse;
    }

    public static double ExpectedFt4Audio(bool inverting, int rxAxis, int txAxis,
        double emittedAudioHz, double rfXitHz) =>
        rxAxis * (inverting ? -1 : 1) * (txAxis * emittedAudioHz + rfXitHz);

    // Native decoder output contains a 35-column message field, followed
    // by decoder quality/AP annotations. They are not transmitted text.
    public static string NativeFt4Message(string raw) =>
        raw.Length <= 24 ? "" : raw.Substring(24, Math.Min(35, raw.Length - 24)).Trim();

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
