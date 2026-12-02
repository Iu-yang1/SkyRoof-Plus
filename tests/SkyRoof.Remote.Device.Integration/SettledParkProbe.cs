using System.Diagnostics;
using SkyRoof.Remote.Ipc;

internal static class SettledParkProbe
{
    internal static async Task RunAsync(DeviceRotator.DeviceRotatorClient client, FakeRigctld rig)
    {
        await client.PointAsync(new RotatorPoint { AzimuthDegrees = 359, ElevationDegrees = 20 });
        var wrapped = new RotatorPoint { AzimuthDegrees = 1, ElevationDegrees = 20, OptimizeTracking = true };
        wrapped.FutureSky.Add(new PassSkyPoint { AzimuthDegrees = 2, ElevationDegrees = 20 });
        wrapped.FutureSky.Add(new PassSkyPoint { AzimuthDegrees = 5, ElevationDegrees = 20 });
        var optimized = await client.PointAsync(wrapped);
        if (Math.Abs(optimized.AzimuthDegrees - 361) > 0.01 || Math.Abs(optimized.ElevationDegrees - 20) > 0.01)
            throw new InvalidOperationException("Tracking path did not cross north via equivalent bearing.");
        var manual = await client.PointAsync(new RotatorPoint { AzimuthDegrees = 1, ElevationDegrees = 20 });
        if (Math.Abs(manual.AzimuthDegrees - 1) > 0.01)
            throw new InvalidOperationException("Path optimization changed explicit manual POINT semantics.");
        Console.WriteLine("PASS: shared path optimizer crosses north via 361 degrees; explicit POINT remains mechanical.");
        var initialStops = rig.Count("S");
        var initialReads = rig.Count("p");
        var clock = Stopwatch.StartNew();
        var request = new RotatorParkRequest { SegmentTimeoutSeconds = 30 };
        request.Waypoints.Add(new RotatorPoint { AzimuthDegrees = 90, ElevationDegrees = 5 });
        request.Waypoints.Add(new RotatorPoint { AzimuthDegrees = 0, ElevationDegrees = 0 });
        var result = await client.ParkAsync(request, deadline: DateTime.UtcNow.AddSeconds(30));
        if (!result.HasPosition || !result.ReadbackFresh || !result.StopTransmitted ||
            Math.Abs(result.AzimuthDegrees) > 0.001 || Math.Abs(result.ElevationDegrees) > 0.001 ||
            rig.Count("S") != initialStops + 1 || rig.Count("p") < initialReads + 9 ||
            clock.Elapsed < TimeSpan.FromSeconds(6))
            throw new InvalidOperationException("RC-3040S settled PARK missing arrival dwell or post-STOP feedback.");
        Console.WriteLine("PASS: RC-3040S settled PARK profile uses legacy arrival/STOP sequence over actual rotctld TCP.");
    }
}
