namespace SkyRoof.Remote.Foundation.IcomLan;

public sealed partial class IcomLanSatelliteCat
{
    // Owned by the Device connection worker, not by the transient UDP session.
    // Never replays a tone write; only restores a previously observed RX VFO.
    public sealed class SplitSelectionRecovery
    {
        internal sealed record Receipt(VfoPair Before, byte? Original);
        internal Receipt? Pending { get; set; }
    }

    public async Task RecoverSplitSelectionAsync(CancellationToken token)
    {
        await _bandGate.WaitAsync(token);
        try { await RecoverSplitSelectionCoreAsync(token); }
        finally { _bandGate.Release(); }
    }

    private async Task RecoverSplitSelectionCoreAsync(CancellationToken token)
    {
        if (_splitRecovery.Pending is not { } pending) return;
        if (await _readbacks.ReadPttAsync(token))
            throw new IOException("Pending split RX restoration requires radio RX.");
        if (!SingleReceiver)
        {
            var sat = await CivSocket.QueryAsync(new(RadioAddress, 0xE0, [0x16, 0x5A], 1), token);
            if (sat[0] != 0)
                throw new IOException("Pending split RX restoration: radio operating mode changed.");
            await _control.SelectBandAsync(false, token);
        }
        var split = await CivSocket.QueryAsync(new(RadioAddress, 0xE0, [0x0F], 1), token);
        if (split[0] != 1)
            throw new IOException("Pending split RX restoration: SPLIT was changed.");
        var current = await ReadVfoPairAsync(token);
        if (current != pending.Before && current != pending.Before.Reversed)
            throw new IOException("Pending split RX restoration: VFO settings changed; cannot infer the original selection.");

        if (pending.Original is byte original)
        {
            await RestoreSplitRxVfoAsync(original, pending.Before, token);
        }
        else if (current != pending.Before)
        {
            // Both fingerprints are distinct here. Selecting A is enough to
            // establish which absolute VFO has the original RX fingerprint.
            await SelectVfoAsync(0, token);
            var selectedA = await ReadVfoPairAsync(token);
            if (selectedA != pending.Before && selectedA != pending.Before.Reversed)
                throw new IOException("Split RX recovery: VFO settings changed during selection.");
            byte rx = selectedA == pending.Before ? (byte)0 : (byte)1;
            _splitRecovery.Pending = new(pending.Before, rx);
            await RestoreSplitRxVfoAsync(rx, pending.Before, token);
        }
        _splitRecovery.Pending = null;
    }
}
