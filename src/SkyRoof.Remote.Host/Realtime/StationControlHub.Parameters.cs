using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

public sealed partial class StationControlHub
{
    public async Task<RemoteRadioParameterReply> ReadRadioParameter(RemoteRadioParameterRequest request)
    {
        await VerifyCurrentSessionAsync(requireOperator: false);
        return await device.AccessParameterAsync(request, false, Context.ConnectionAborted);
    }

    public async Task<RemoteRadioParameterReply> WriteRadioParameter(RemoteRadioParameterRequest request)
    {
        await VerifyCurrentSessionAsync(requireOperator: true);
        return await device.AccessParameterAsync(request, true, Context.ConnectionAborted);
    }
}
