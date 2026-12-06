using Grpc.Core;
using SkyRoof.Remote.Foundation.IcomLan;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Device;

public sealed partial class StationDeviceService
{
    public override Task<RadioParameterReply> ReadParameter(RadioParameterRequest request, ServerCallContext context) =>
        AccessParameterAsync(request, false, context.CancellationToken);

    public override Task<RadioParameterReply> WriteParameter(RadioParameterRequest request, ServerCallContext context) =>
        AccessParameterAsync(request, true, context.CancellationToken);

    private async Task<RadioParameterReply> AccessParameterAsync(RadioParameterRequest request, bool write, CancellationToken ct)
    {
        await _commands.WaitAsync(ct);
        try
        {
            if (request.Parameter.StartsWith("HAMLIB_", StringComparison.Ordinal))
            {
                if (cat is not RadioCatBackend backend || !backend.SupportsHamlibParameters)
                    throw new InvalidOperationException("Hamlib parameters require rigctld or rigctld-split.");
                if (request.Sub) throw new ArgumentException("Hamlib parameters use the selected receiver.");
                string reply = await backend.AccessHamlibParameterAsync(request.Parameter,
                    write ? request.Value : null, ct);
                if (write) ++_revision;
                return new() { Parameter = request.Parameter, Value = reply };
            }
            if (write && request.Parameter == "CW_PITCH") throw new ArgumentException("CW pitch is read-only in this interface.");
            var parameter = IcomRadioParameter.Resolve(request.Parameter, request.Sub, request.Range, request.Edge);
            string? value = write ? parameter.Decode(parameter.Encode(request.Value)) : null;
            string actual = cat switch
            {
                NativeIcomCatBackend native => await native.ParameterAsync(request.Parameter, request.Sub, value, request.Range, request.Edge, ct),
                RadioCatBackend skycat => await skycat.ParameterAsync(parameter, request.Sub, value, ct),
                _ => throw new InvalidOperationException("Radio parameter not supported by this CAT backend.")
            };
            if (write) ++_revision;
            return new() { Parameter = request.Parameter, Sub = request.Sub, Value = actual };
        }
        catch (ArgumentException e) { throw new RpcException(new Status(StatusCode.InvalidArgument, e.Message)); }
        catch (InvalidOperationException e) { throw new RpcException(new Status(StatusCode.FailedPrecondition, e.Message)); }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or TimeoutException or OperationCanceledException)
        { throw FailedCat(e); }
        finally { _commands.Release(); }
    }
}
