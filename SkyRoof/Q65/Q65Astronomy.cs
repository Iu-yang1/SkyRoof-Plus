using SkyRoof.Orbit.Contracts;
using VE3NEA;

namespace SkyRoof;

internal static class Q65Astronomy
{
    private static GroundStationSpec Station(string grid, double height)
    {
        var point = GridSquare.ToGeoPoint(grid);
        return new(point.Latitude, point.Longitude, height);
    }

    internal static EmePathPrediction Predict(string localGrid, double height, string peerGrid, DateTimeOffset utc)
    {
        var moon = OrbitBackendRegistry.CreateCelestialTrack("MOON");
        if (moon is not IEmeOrbitTrack eme) throw new InvalidOperationException("EME path unavailable.");
        var local = Station(localGrid, height);
        var peer = string.IsNullOrWhiteSpace(peerGrid) ? local : Station(peerGrid, 0);
        return eme.PredictEmePath(local, peer, utc);
    }

    // Nominal frequency is the USB dial, not tone zero. Apply the ratio to
    // the RF tone, then subtract the local audio offset to obtain the CAT dial.
    internal static double RxDial(double dial, double af, EmePathPrediction path) =>
        (dial + af) * path.ReceiveRatio - af;
    internal static double TxDial(double dial, double af, EmePathPrediction path) =>
        (dial + af) / path.TransmitRatio - af;

    public static string Read(string localGrid, double height, string peerGrid, double hz, DateTimeOffset utc)
    {
        var moon = OrbitBackendRegistry.CreateCelestialTrack("MOON");
        var local = Station(localGrid, height);
        bool peerKnown = !string.IsNullOrWhiteSpace(peerGrid);
        var peer = peerKnown ? Station(peerGrid, 0) : local;
        var here = moon.Observe(local, utc);
        var there = moon.Observe(peer, utc);
        if (moon is not IEmeOrbitTrack eme) throw new InvalidOperationException("EME path unavailable.");
        var path = eme.PredictEmePath(local, peer, utc);
        double rx = hz * (path.ReceiveRatio - 1);
        double tx = hz / path.TransmitRatio - hz;
        string geometry = peerKnown ? $"DX {there.AzimuthDegrees:F1}°/{there.ElevationDegrees:F1}°" : "Self echo";
        return $"{utc:HH:mm:ss} UTC   Moon AZ {here.AzimuthDegrees:F1}° EL {here.ElevationDegrees:F1}°  {geometry}\n" +
            $"Range {here.RangeMetres / 1000:F0} km   RX Δ {rx:+0.0;-0.0;0} Hz   TX correction {tx:+0.0;-0.0;0} Hz\n" +
            $"Path delay RX {path.IncomingDelaySeconds:F3} s / TX {path.OutgoingDelaySeconds:F3} s   {here.DataQuality}";
    }
}
