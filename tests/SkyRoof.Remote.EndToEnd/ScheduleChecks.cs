using SkyRoof.Remote.Ipc;
using SkyRoof.RemoteDesktop;
using SkyRoof.Remote.Host.Realtime;

internal static class ScheduleChecks
{
    internal static async Task RunAsync(string pipe, RemoteTrackingRequest source, FakeRigctld rotator)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var ct = timeout.Token;
        var request = new TrackingRequest
        {
            TleLine1 = source.TleLine1, TleLine2 = source.TleLine2,
            LatitudeDegrees = source.LatitudeDegrees, LongitudeDegrees = source.LongitudeDegrees,
            HeightMetres = source.HeightMetres, DownlinkHz = 145900000, UplinkHz = 435650000,
            CorrectDownlink = true, CorrectUplink = true, ElevationMaskDegrees = 0
        };
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var plan = new PassSchedulePlan { FinishCurrent = true };
        plan.Passes.Add(new ScheduledPass { Id = "a", StartUtcMs = now, EndUtcMs = now + 5000, Tracking = request, Priority = 1 });
        plan.Passes.Add(new ScheduledPass { Id = "b", StartUtcMs = now + 2000, EndUtcMs = now + 12000, Tracking = request, Priority = 2, RecordIq = true });
        if (PassScheduleSelection.Choose(plan, now + 3000, "a")?.Id != "a" ||
            PassScheduleSelection.Choose(plan, now + 5000, "a")?.Id != "b")
            throw new InvalidDataException("Finish-current overlap selection failed.");
        plan.FinishCurrent = false;
        if (PassScheduleSelection.Choose(plan, now + 3000, "a")?.Id != "b")
            throw new InvalidDataException("Priority overlap selection failed.");
        VerifyHighestElevation(plan, now);
        plan.HighestElevation = false;
        plan.FinishCurrent = true;
        PassScheduleStatus first;
        using (var client = new StationIpcClient(pipe))
        {
            first = await client.StartScheduleAsync(plan, ct);
            await WaitAsync(client, x => x.ActivePassId == "a", ct);
        }
        using var observer = new StationIpcClient(pipe);
        await WaitAsync(observer, x => x.ActivePassId == "b", ct);
        var recording = await observer.StationRecordingAsync(ct);
        if (!recording.Running || recording.Kind != StationSignalKind.StationSignalIqCf32)
            throw new InvalidDataException("Scheduled IQ recording did not start.");
        if (!(await observer.StopScheduleAsync("stale", ct)).Running)
            throw new InvalidDataException("Stale STOP affected current schedule.");
        var stopped = await observer.StopScheduleAsync(first.Id, ct);
        if (stopped.Running || (await observer.TrackingAsync(ct)).Running || (await observer.StationRecordingAsync(ct)).Running)
            throw new InvalidDataException("Schedule stop left tracking active.");
        Console.WriteLine("PASS: multi-pass Station scheduling, overlap policy, disconnect continuation and stale STOP.");
        await VerifyPreparationAsync(observer, request, rotator);
    }

    private static async Task VerifyPreparationAsync(StationIpcClient client, TrackingRequest request, FakeRigctld rotator)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        var tracking = request.Clone();
        tracking.PointRotator = true;
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var plan = new PassSchedulePlan { PreselectRadio = true, PrepositionRotator = true };
        plan.Passes.Add(new ScheduledPass { Id = "preparation", StartUtcMs = now + 8000,
            EndUtcMs = now + 23000, Tracking = tracking });
        int points = rotator.CountPrefix("P ");
        var started = await client.StartScheduleAsync(plan, ct);
        try
        {
            await WaitAsync(client, x => x.PreselectedPassId == "preparation" &&
                x.PrepositionedPassId == "preparation" && x.ActivePassId.Length == 0, ct);
            if (rotator.CountPrefix("P ") != points + 1 || (await client.StationRecordingAsync(ct)).Running)
                throw new InvalidDataException("Preposition failed or started recording early.");
            if (!(await client.StopAsync(ct)).StopTransmitted)
                throw new InvalidDataException("Preposition STOP not transmitted.");
            int stoppedPoints = rotator.CountPrefix("P ");
            await WaitAsync(client, x => x.ActivePassId == "preparation", ct);
            await Task.Delay(1200, ct);
            if ((await client.TrackingAsync(ct)).PointRotator || rotator.CountPrefix("P ") != stoppedPoints)
                throw new InvalidDataException("Schedule restarted pointing after preposition STOP.");
            Console.WriteLine("PASS: idle preselection, AOS preposition and STOP across pass activation.");
        }
        finally { await client.StopScheduleAsync(started.Id, CancellationToken.None); }
    }

    private static void VerifyHighestElevation(PassSchedulePlan plan, long now)
    {
        plan.HighestElevation = true;
        plan.ElevationHysteresisDegrees = 2;
        var utc = now + 3000;
        if (PassScheduleSelection.Choose(plan, utc, "a", p => p.Id == "a" ? 20 : 22)?.Id != "a" ||
            PassScheduleSelection.Choose(plan, utc, "a", p => p.Id == "a" ? 20 : 22.1)?.Id != "b" ||
            PassScheduleSelection.Choose(plan, utc, "", p => p.Id == "a" ? 40 : 20)?.Id != "a" ||
            PassScheduleSelection.Choose(plan, now + 12000, "b", _ => 40) is not null)
            throw new InvalidDataException("Highest elevation hysteresis or LOS selection failed.");
    }

    private static async Task WaitAsync(StationIpcClient client, Func<PassScheduleStatus,bool> predicate, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            if (predicate(await client.GetScheduleAsync(ct))) return;
            await Task.Delay(100, ct);
        }
        throw new TimeoutException("Schedule transition missing.");
    }
}
