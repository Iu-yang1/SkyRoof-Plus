using System.Net.Http.Json;
using Grpc.Core;
using SkyRoof.Remote.Ipc;
using SkyRoof.RemoteDesktop;

internal static class TargetGroupChecks
{
    internal static async Task RunAsync(string pipe, HttpClient admin)
    {
        using var client = new StationIpcClient(pipe);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        var initial = await client.ListGroupsAsync(ct);
        var group = new StationTargetGroup { Id = Guid.NewGuid().ToString("N"), Name = "Integration group" };
        var fixture = TrackingChecks.Request();
        var tracking = new TrackingRequest { TleLine1 = fixture.TleLine1, TleLine2 = fixture.TleLine2,
            LatitudeDegrees = fixture.LatitudeDegrees, LongitudeDegrees = fixture.LongitudeDegrees,
            HeightMetres = fixture.HeightMetres, DownlinkHz = fixture.DownlinkHz, UplinkHz = fixture.UplinkHz };
        group.Targets.Add(new StationTargetPreset { Id = Guid.NewGuid().ToString("N"), Label = "Vanguard", Tracking = tracking, Priority = 4, RecordAudio = true });
        group.Targets.Add(new StationTargetPreset { Id = Guid.NewGuid().ToString("N"), Label = "Filtered", Tracking = tracking, MinimumPeakDegrees = 90 });
        var request = new StationGroupMutation { Group = group, ExpectedRevision = initial.Revision };
        var saved = await client.SaveGroupAsync(request, ct);
        if (saved.Revision != initial.Revision + 1) throw new InvalidDataException("Group revision was not advanced.");
        using var response = await admin.GetAsync("/api/v1/station/groups", ct);
        response.EnsureSuccessStatusCode();
        if (!(await response.Content.ReadAsStringAsync(ct)).Contains(group.Id, StringComparison.Ordinal))
            throw new InvalidDataException("Native group not visible to Web.");
        try { await client.SaveGroupAsync(request, ct); throw new InvalidDataException("Stale group write accepted."); }
        catch (RpcException e) when (e.StatusCode == StatusCode.FailedPrecondition) { }
        long start = fixture.UtcUnixMilliseconds - 300000;
        var plan = await client.PlanGroupAsync(new StationGroupSearch { GroupId = group.Id, StartUtcMilliseconds = start,
            EndUtcMilliseconds = start + 900000, FinishCurrent = true }, ct);
        if (!plan.Passes.Any(p => p.Label == "Vanguard" && p.RecordAudio && p.Priority == 4 && p.MaximumElevationDegrees > 0 &&
            p.SkyPath.Count > 1 && p.CulminationUtcMs >= p.StartUtcMs && p.CulminationUtcMs <= p.EndUtcMs) ||
            plan.Passes.Any(p => p.Label == "Filtered"))
            throw new InvalidDataException("Group prediction/filter did not produce expected pass.");
        using var deleted = await admin.PostAsJsonAsync("/api/v1/station/groups/save",
            new { expectedRevision = saved.Revision.ToString(), group = new { id = group.Id }, delete = true }, ct);
        deleted.EnsureSuccessStatusCode();
        if ((await client.ListGroupsAsync(ct)).Groups.Any(g => g.Id == group.Id))
            throw new InvalidDataException("Web delete not reflected on native client.");
        Console.WriteLine("PASS: Station group persistence, shared native/Web CRUD and stale-write rejection.");
    }
}
