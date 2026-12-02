using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

internal sealed class WsprBeaconSession(AutoQsoJob job, AutoQsoStart request, AutoQsoRadio radio)
{
    internal async Task RunAsync()
    {
        var tx = new NativeAutoTransmitter(job, request, radio);
        var encoded = await tx.EncodeAsync(request.BeaconMessage);
        long slot = tx.NextSlot();
        for (int sent = 0; sent < request.Attempts; sent++)
        {
            job.EnsureAuthorized();
            // If the process was suspended, select a future slot, never replay a missed beacon.
            if (tx.Target(slot) - NativeAutoTransmitter.NowNs < 1_000_000_000L)
                slot = tx.NextSlot();
            await job.PublishAsync("scheduled", new { state = "scheduled", mode = "WSPR", slotIndex = slot,
                slotSeconds = 120, message = request.BeaconMessage, sent, total = request.Attempts });
            await tx.SendAsync(encoded, slot);
            await job.PublishAsync("sent", new { state = "sent", mode = "WSPR", slotIndex = slot,
                slotSeconds = 120, sent = sent + 1, total = request.Attempts });
            slot = checked(slot + request.BeaconIntervalSlots);
        }
        await job.PublishAsync("completed", new { state = "completed", mode = "WSPR", sent = request.Attempts });
    }
}
