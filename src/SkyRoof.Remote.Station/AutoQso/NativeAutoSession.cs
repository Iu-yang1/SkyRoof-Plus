using SkyRoof.Remote.Foundation.Digital;
using SkyRoof.Remote.Ipc;
using SkyRoof.Remote.SignalBus;

namespace SkyRoof.Remote.Station;

internal sealed partial class NativeAutoSession(AutoQsoJob job, AutoQsoStart request, AutoQsoRadio radio)
{
    private readonly NativeAutoTransmitter tx = new(job, request, radio);
    private readonly SignalCursor cursor = new();
    private ulong resultEpoch;
    private ulong? sourceEpoch;
    private long? sourceGeneration;

    internal async Task RunAsync(Ft4QsoSequence qso, NamedSignalRing ring)
    {
        resultEpoch = ring.StreamEpoch;
        var encoded = await tx.EncodeAsync(qso.Message ?? throw new InvalidOperationException("No initial message."));
        long slot = tx.NextSlot();
        await PublishAsync(qso, "started", slot);
        int misses = 0;
        while (!qso.Finished)
        {
            job.EnsureAuthorized();
            await PublishAsync(qso, "transmitting", slot);
            await tx.SendAsync(encoded, slot);
            qso.Sent();
            await PublishAsync(qso, "sent", slot);
            if (qso.Finished) break;
            long next = slot + 2;
            var received = await ReceiveAsync(ring, slot + 1, tx.Target(next) - 1_500_000_000L);
            if (received is null && request.Mode == "FT8")
            {
                await PublishAsync(qso, "early-window-missed", next);
                next += 2;
                received = await ReceiveAsync(ring, slot + 1, tx.Target(next) - 1_500_000_000L);
            }
            if (received is null)
            {
                await PublishAsync(qso, "rx-window-missed", next);
                throw new InvalidOperationException("No timely native RX evidence; automatic TX stopped.");
            }
            qso.Observe(received);
            qso.FinishReceiveWindow();
            if (qso.Finished) break;
            encoded = await tx.EncodeAsync(qso.Message ?? throw new InvalidOperationException("No next message."));
            if (tx.Target(next) - NativeAutoTransmitter.NowNs < 1_000_000_000L)
            {
                next += 2;
                misses++;
                await PublishAsync(qso, "tx-window-missed", next);
                if (misses >= request.Attempts) throw new InvalidOperationException("Repeated native TX deadline misses.");
            }
            else misses = 0;
            slot = next;
        }
        await PublishAsync(qso, qso.Stage == Ft4Exchange.Complete ? "completed" : "attempts-exhausted", slot);
    }

    private Task PublishAsync(Ft4QsoSequence qso, string state, long slot) =>
        job.PublishAsync(state, new { state, mode = request.Mode, slotIndex = slot, slotSeconds = tx.Seconds,
            stage = qso.Stage.ToString(), peer = qso.Peer, message = qso.Message, grid = qso.PeerGrid,
            reportSent = qso.ReportSent, reportReceived = qso.ReportReceived });
}
