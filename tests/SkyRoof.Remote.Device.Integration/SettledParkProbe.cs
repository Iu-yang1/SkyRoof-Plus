using System.Diagnostics;
using SkyRoof.Remote.Ipc;

internal static class SettledParkProbe
{
    internal static async Task RunAsync(DeviceRotator.DeviceRotatorClient client, FakeRigctld rig)
    {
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
