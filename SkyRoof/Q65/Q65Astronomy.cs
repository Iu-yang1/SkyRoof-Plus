using SkyRoof.Orbit.Contracts;
using VE3NEA;

namespace SkyRoof;

internal sealed record Q65AstronomySnapshot(DateTimeOffset Utc, OrbitObservation Local,
    OrbitObservation? Peer, EmePathPrediction Self, EmePathPrediction Mutual,
    string PeerGrid, double NominalHz);

internal static class Q65Astronomy
{
    private static readonly object MoonGate = new();
    private static (IOrbitBackend Backend, IOrbitTrack Track)? cachedMoon;

    private static IOrbitTrack Moon()
    {
        var backend = OrbitBackendRegistry.Capture().Backend;
        if (backend is not ICelestialOrbitBackend celestial)
            throw new InvalidOperationException("The Orekit planetary backend is not initialized.");
        lock (MoonGate)
        {
            if (cachedMoon is { } cache && ReferenceEquals(cache.Backend, backend)) return cache.Track;
            var track = celestial.CreateCelestialTrack("MOON");
            cachedMoon = (backend, track);
            return track;
        }
    }

    private static GroundStationSpec Station(string grid, double height)
    {
        var point = GridSquare.ToGeoPoint(grid);
        return new(point.Latitude, point.Longitude, height);
    }

    internal static EmePathPrediction Predict(string localGrid, double height, string peerGrid, DateTimeOffset utc)
    {
        var moon = Moon();
        if (moon is not IEmeOrbitTrack eme) throw new InvalidOperationException("EME path unavailable.");
        var local = Station(localGrid, height);
        var peer = string.IsNullOrWhiteSpace(peerGrid) ? local : Station(peerGrid, 0);
        return eme.PredictEmePath(local, peer, utc);
    }

    internal static double RxDial(double dial, double af, EmePathPrediction path) =>
        (dial + af) * path.ReceiveRatio - af;
    internal static double TxDial(double dial, double af, EmePathPrediction path) =>
        (dial + af) / path.TransmitRatio - af;

    // Exact directional ratios; references follow WSJT-X Doppler methods.
    internal static double ReceiveDial(Q65DopplerMode mode, double dial, double af,
        EmePathPrediction self, EmePathPrediction mutual) => mode switch
    {
        Q65DopplerMode.FullToDx or Q65DopplerMode.OnDxEcho or Q65DopplerMode.RxOnly => RxDial(dial, af, mutual),
        Q65DopplerMode.OwnEcho => RxDial(dial, af, self),
        Q65DopplerMode.ConstantOnMoon => (dial + af) * RequireLeg(self.LocalReceiveRatio) - af,
        _ => dial
    };

    internal static double TransmitDial(Q65DopplerMode mode, double dial, double af,
        EmePathPrediction self, EmePathPrediction mutual, double peerEchoReceiveRatio = 1) => mode switch
    {
        Q65DopplerMode.FullToDx => TxDial(dial, af, mutual),
        Q65DopplerMode.ConstantOnMoon => (dial + af) / RequireLeg(self.LocalTransmitRatio) - af,
        Q65DopplerMode.OnDxEcho => (dial + af) * RequireLeg(peerEchoReceiveRatio) / mutual.TransmitRatio - af,
        Q65DopplerMode.CallDx => TxDial(dial, af, self),
        _ => dial
    };

    private static double RequireLeg(double? ratio) => ratio is double value && double.IsFinite(value) && value > 0
        ? value : throw new InvalidOperationException("EME one-way ratio unavailable.");

    private static void RequirePeer(Q65DopplerMode mode, string peerGrid)
    {
        if (mode is (Q65DopplerMode.FullToDx or Q65DopplerMode.OnDxEcho) && string.IsNullOrWhiteSpace(peerGrid))
            throw new InvalidOperationException("DX grid required for this Doppler reference.");
    }

    internal sealed record DopplerRequest(Q65DopplerMode Mode, string LocalGrid, double Height, string PeerGrid, double Dial, double Af);

    internal static double CalculateRx(DopplerRequest request, DateTimeOffset utc)
    {
        var (mode, localGrid, height, peerGrid, dial, af) = request;
        if (mode is Q65DopplerMode.None or Q65DopplerMode.NominalCat or Q65DopplerMode.CallDx) return dial;
        RequirePeer(mode, peerGrid);
        var moon = Moon();
        if (moon is not IEmeOrbitTrack eme) throw new InvalidOperationException("EME path unavailable.");
        var local = Station(localGrid, height);
        var peer = string.IsNullOrWhiteSpace(peerGrid) ? local : Station(peerGrid, 0);
        var self = eme.PredictEmePath(local, local, utc);
        var mutual = peer == local ? self : eme.PredictEmePath(local, peer, utc);
        return ReceiveDial(mode, dial, af, self, mutual);
    }

    internal static double CalculateTx(DopplerRequest request, DateTimeOffset utc)
    {
        var (mode, localGrid, height, peerGrid, dial, af) = request;
        if (mode is Q65DopplerMode.None or Q65DopplerMode.NominalCat or Q65DopplerMode.OwnEcho or Q65DopplerMode.RxOnly) return dial;
        RequirePeer(mode, peerGrid);
        var moon = Moon();
        if (moon is not IEmeOrbitTrack eme) throw new InvalidOperationException("EME path unavailable.");
        var local = Station(localGrid, height);
        var peer = string.IsNullOrWhiteSpace(peerGrid) ? local : Station(peerGrid, 0);
        var self = eme.PredictEmePath(local, local, utc);
        var mutual = peer == local ? self : eme.PredictEmePath(local, peer, utc);
        double peerEcho = mode == Q65DopplerMode.OnDxEcho
            ? eme.PredictEmePath(peer, peer, utc.AddSeconds(mutual.OutgoingDelaySeconds)).ReceiveRatio : 1;
        return TransmitDial(mode, dial, af, self, mutual, peerEcho);
    }

    internal static Q65AstronomySnapshot ReadSnapshot(string localGrid, double height, string peerGrid,
        double hz, DateTimeOffset utc)
    {
        var moon = Moon();
        if (moon is not IEmeOrbitTrack eme) throw new InvalidOperationException("EME path unavailable.");
        var local = Station(localGrid, height);
        bool peerKnown = !string.IsNullOrWhiteSpace(peerGrid);
        var peer = peerKnown ? Station(peerGrid, 0) : local;
        var here = moon.Observe(local, utc);
        var there = peerKnown ? moon.Observe(peer, utc) : null;
        var self = eme.PredictEmePath(local, local, utc);
        var mutual = peer == local ? self : eme.PredictEmePath(local, peer, utc);
        return new(utc, here, there, self, mutual, peerGrid, hz);
    }

    internal static OrbitPass? CommonWindow(string localGrid, double height, string peerGrid, DateTimeOffset utc)
    {
        if (string.IsNullOrWhiteSpace(peerGrid)) return null;
        var moon = Moon();
        var local = Station(localGrid, height);
        var peer = Station(peerGrid, 0);
        var windows = OrbitPassPredictor.FindPasses(t => Math.Min(moon.Observe(local, t).ElevationDegrees,
            moon.Observe(peer, t).ElevationDegrees), utc, utc.AddHours(48), 0, TimeSpan.FromMinutes(5));
        return windows.FirstOrDefault(w => w.EndUtc > utc);
    }
}
