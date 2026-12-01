using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

public sealed partial class TrackingService
{
    private readonly StationTargetGroupStore targetGroups = new();

    public override Task<StationTargetGroups> ListGroups(TrackingJobQuery request, ServerCallContext context) =>
        Task.FromResult(targetGroups.List());

    public override Task<StationTargetGroups> SaveGroup(StationGroupMutation request, ServerCallContext context) =>
        Task.FromResult(targetGroups.Save(request));

    public override Task<PassSchedulePlan> PlanGroup(StationGroupSearch request, ServerCallContext context)
    {
        var group = targetGroups.List().Groups.FirstOrDefault(g => g.Id == request.GroupId)
            ?? throw new RpcException(new Status(StatusCode.NotFound, "Target group not found."));
        var result = new PassSchedulePlan { FinishCurrent = request.FinishCurrent, ResumeAfterRestart = request.ResumeAfterRestart };
        var passes = new List<ScheduledPass>();
        foreach (var target in group.Targets)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            try
            {
                var prediction = calculator.PlanPasses(new PassSearchRequest
                {
                    Tracking = target.Tracking, StartUtcMilliseconds = request.StartUtcMilliseconds,
                    EndUtcMilliseconds = request.EndUtcMilliseconds
                }, context.CancellationToken);
                foreach (var window in prediction.Passes.Where(p => p.MaximumElevationDegrees >= target.MinimumPeakDegrees))
                {
                    var pass = new ScheduledPass
                    {
                        Id = Guid.NewGuid().ToString("N"), Label = target.Label, Tracking = target.Tracking.Clone(),
                        StartUtcMs = window.AosUtcMilliseconds, EndUtcMs = window.LosUtcMilliseconds,
                        Priority = target.Priority, RecordAudio = target.RecordAudio, RecordIq = target.RecordIq, MaximumElevationDegrees = window.MaximumElevationDegrees,
                        CulminationUtcMs = window.CulminationUtcMilliseconds
                    };
                    pass.SkyPath.AddRange(window.SkyPath);
                    passes.Add(pass);
                }
            }
            catch (Exception error) when (error is ArgumentException or FormatException or OverflowException or IOException or
                Newtonsoft.Json.JsonException or System.Text.Json.JsonException or org.orekit.errors.OrekitException)
            { throw new RpcException(new Status(StatusCode.InvalidArgument, target.Label + ": " + error.Message)); }
        }
        result.Passes.AddRange(passes.OrderBy(p => p.StartUtcMs).ThenByDescending(p => p.Priority).ThenBy(p => p.Label, StringComparer.Ordinal));
        return Task.FromResult(result);
    }
}
