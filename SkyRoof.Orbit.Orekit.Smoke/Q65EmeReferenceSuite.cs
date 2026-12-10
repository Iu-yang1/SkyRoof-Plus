using SkyRoof.Orbit.Contracts;

internal static class Q65EmeReferenceSuite
{
    internal static void Run(IOrbitTrack moon, GroundStationSpec local, DateTimeOffset epoch)
    {
        if (moon is not IEmeOrbitTrack track) throw new InvalidDataException("Missing EME path");
        var peer = new GroundStationSpec(47.5, 8.5, 500);
        foreach (var dx in new[] { local, peer })
            foreach (int hour in new[] { 0, 6, 12, 18 })
                Compare(track, local, dx, epoch.AddHours(hour));
        CompareWindow(moon, local, peer, epoch);
    }

    private static void Compare(IEmeOrbitTrack track, GroundStationSpec local, GroundStationSpec peer, DateTimeOffset utc)
    {
        var center = track.PredictEmePath(local, peer, utc);
        var before = track.PredictEmePath(local, peer, utc.AddSeconds(-.5));
        var after = track.PredictEmePath(local, peer, utc.AddSeconds(.5));
        double rx = 1 - (after.IncomingDelaySeconds - before.IncomingDelaySeconds);
        double tx = 1 / (1 + after.OutgoingDelaySeconds - before.OutgoingDelaySeconds);
        if (center.IncomingDelaySeconds is < 2.2 or > 2.9 || center.OutgoingDelaySeconds is < 2.2 or > 2.9 ||
            Math.Abs(rx - center.ReceiveRatio) > 2e-9 || Math.Abs(tx - center.TransmitRatio) > 2e-9)
            throw new InvalidDataException("Q65 EME frequency ratios disagree with independent delay derivative");
        foreach (double rf in new[] { 144120000d, 432080000d, 1296065000d })
            Console.WriteLine($"Q65 EME {utc:O} RF={rf:F0} RX error={rf * Math.Abs(rx - center.ReceiveRatio):F6} Hz TX error={rf * Math.Abs(1 / tx - 1 / center.TransmitRatio):F6} Hz");
    }

    private static void CompareWindow(IOrbitTrack moon, GroundStationSpec local, GroundStationSpec peer, DateTimeOffset utc)
    {
        double Elevation(DateTimeOffset at) => Math.Min(moon.Observe(local, at).ElevationDegrees, moon.Observe(peer, at).ElevationDegrees);
        var windows = OrbitPassPredictor.FindPasses(Elevation, utc, utc.AddHours(48), 0, TimeSpan.FromMinutes(5));
        if (windows.Count == 0) throw new InvalidDataException("Expected common lunar visibility within 48 hours");
        foreach (var window in windows)
        {
            var mid = window.StartUtc.AddTicks((window.EndUtc - window.StartUtc).Ticks / 2);
            if (Elevation(mid) < 0) throw new InvalidDataException("Common window is below horizon");
            if (window.ActualAos && (Elevation(window.StartUtc.AddSeconds(-2)) >= 0 || Elevation(window.StartUtc.AddSeconds(2)) < 0))
                throw new InvalidDataException("Common AOS bracket mismatch");
            if (window.ActualLos && (Elevation(window.EndUtc.AddSeconds(-2)) < 0 || Elevation(window.EndUtc.AddSeconds(2)) >= 0))
                throw new InvalidDataException("Common LOS bracket mismatch");
        }
        Console.WriteLine("PASS: Q65 real DE430 common-window boundaries and two-station light-time derivative");
    }
}
