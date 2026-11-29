using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

public sealed class StationAutoQsoService(StationAutoQsoWorker worker) : StationAutoQso.StationAutoQsoBase
{
    public override Task<AutoQsoStatus> Start(AutoQsoStart request, ServerCallContext context) =>
        worker.BeginAsync(request, context.CancellationToken);

    public override Task<AutoQsoStatus> Status(AutoQsoQuery request, ServerCallContext context) =>
        Task.FromResult(worker.Status(request));

    public override Task<AutoQsoEvents> Events(AutoQsoQuery request, ServerCallContext context) =>
        Task.FromResult(worker.Events(request));

    public override Task<AutoQsoStatus> Renew(AutoQsoQuery request, ServerCallContext context) =>
        Task.FromResult(worker.Renew(request));

    public override Task<AutoQsoStatus> Stop(AutoQsoQuery request, ServerCallContext context) =>
        worker.StopJobAsync(request, context.CancellationToken);

    public override Task<AutoQsoStatus> Active(AutoQsoActiveQuery request, ServerCallContext context) =>
        Task.FromResult(worker.ActiveStatus());
}
