using Grpc.Core;
using Microsoft.AspNetCore.SignalR;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

public sealed record RemoteRadioParameterRequest(string Parameter, bool Sub, string Value, int Range, int Edge);
public sealed record RemoteRadioParameterReply(string Parameter, bool Sub, string Value);

public sealed partial class StationDeviceBridge
{
    internal async Task<RemoteRadioParameterReply> AccessParameterAsync(RemoteRadioParameterRequest request,
        bool write, CancellationToken token)
    {
        var command = new RadioParameterRequest
        {
            Parameter = request.Parameter, Sub = request.Sub, Value = request.Value,
            Range = request.Range, Edge = request.Edge
        };
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(8);
            using var call = write
                ? Client.WriteParameterAsync(command, deadline: deadline, cancellationToken: token)
                : Client.ReadParameterAsync(command, deadline: deadline, cancellationToken: token);
            var actual = await call.ResponseAsync;
            return new(actual.Parameter, actual.Sub, actual.Value);
        }
        catch (RpcException error)
        {
            throw new HubException("Radio parameter: " + error.Status.Detail);
        }
    }
}
