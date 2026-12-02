using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using SkyRoof.Remote.Host.Realtime;

internal static class RadioParameterChecks
{
    private static RemoteRadioParameterRequest Gain(string value = "") => new("RF_GAIN", false, value, 1, 1);

    internal static async Task VerifyOperatorAsync(HubConnection hub, FakeRigctld radio)
    {
        var initial = await hub.InvokeAsync<RemoteRadioParameterReply>("ReadRadioParameter", Gain());
        if (initial.Value != "127") throw new InvalidDataException("Initial RF gain readback incorrect.");
        var result = await hub.InvokeAsync<RemoteRadioParameterReply>("WriteRadioParameter", Gain("200"));
        if (result.Value != "200" || radio.Count("U RF_GAIN 200") != 1)
            throw new InvalidDataException("SignalR RF gain write/readback mismatch.");
        var scope = await hub.InvokeAsync<RemoteRadioParameterReply>("WriteRadioParameter",
            new RemoteRadioParameterRequest("SPAN", true, "50000", 1, 1));
        if (!scope.Sub || scope.Value != "50000" || radio.Count("U SCOPE_SPAN SUB 50000") != 1)
            throw new InvalidDataException("SignalR scope selector mismatch.");
        await DeniedAsync(() => hub.InvokeAsync<RemoteRadioParameterReply>("WriteRadioParameter", Gain("256")));
        if (radio.Count("U RF_GAIN 256") != 0)
            throw new InvalidDataException("Invalid RF gain reached CAT.");
    }

    internal static async Task VerifyViewerAsync(HubConnection hub, FakeRigctld radio)
    {
        var result = await hub.InvokeAsync<RemoteRadioParameterReply>("ReadRadioParameter", Gain());
        if (result.Value != "200") throw new InvalidDataException("Viewer readback mismatch.");
        await DeniedAsync(() => hub.InvokeAsync<RemoteRadioParameterReply>("WriteRadioParameter", Gain("100")));
        if (radio.Count("U RF_GAIN 100") != 0)
            throw new InvalidDataException("Viewer write reached CAT.");
    }

    private static async Task DeniedAsync(Func<Task> action)
    {
        try { await action(); }
        catch (HubException) { return; }
        throw new InvalidDataException("Invalid or unauthorized parameter accepted.");
    }
}
