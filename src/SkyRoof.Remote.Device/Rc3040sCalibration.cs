using System.Globalization;
using SkyRoof.NativeRotator;

namespace SkyRoof.Remote.Device;

// Physical shaft angle = controller-reported angle + measured zero offset.
internal readonly record struct Rc3040sCalibration(double Azimuth, double Elevation)
{
    internal static Rc3040sCalibration FromEnvironment() =>
        new(Read("SKYROOF_ROTATOR_AZ_OFFSET_DEG", 450),
            Read("SKYROOF_ROTATOR_EL_OFFSET_DEG", 180));

    private static double Read(string name, double limit)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(value)) return 0;
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double angle) ||
            !double.IsFinite(angle) || Math.Abs(angle) > limit)
            throw new ArgumentException("Invalid RC-3040S calibration offset: " + name);
        return angle;
    }

    internal RotatorPosition ToPhysical(RotatorPosition raw) =>
        new(raw.Azimuth + Azimuth, raw.Elevation + Elevation);

    internal bool HasReachableTravel(double minAz, double maxAz, double minEl, double maxEl) =>
        minAz < maxAz && minEl < maxEl &&
        Math.Ceiling(minAz - Azimuth) < Math.Floor(maxAz - Azimuth) &&
        Math.Ceiling(minEl - Elevation) < Math.Floor(maxEl - Elevation);

    internal RotatorPosition ToWire(double az, double el, double minAz, double maxAz, double minEl, double maxEl) =>
        new(Axis(az, Azimuth, minAz, maxAz, 450), Axis(el, Elevation, minEl, maxEl, 180));

    private static double Axis(double physical, double correction, double min, double max, int hardwareMax)
    {
        double lower = Math.Max(0, Math.Ceiling(min - correction));
        double upper = Math.Min(hardwareMax, Math.Floor(max - correction));
        return Math.Clamp(Math.Round(physical - correction, MidpointRounding.AwayFromZero), lower, upper);
    }
}
