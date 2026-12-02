namespace SkyRoof.Remote.Foundation.IcomLan;

public sealed partial class IcomLanSatelliteCat
{
    internal readonly record struct VfoFingerprint(long Frequency, byte Mode, byte Data, byte Filter);
    internal readonly record struct VfoPair(VfoFingerprint Selected, VfoFingerprint Unselected)
    {
        internal VfoPair Reversed => new(Unselected, Selected);
    }

    private async Task<VfoFingerprint> ReadVfoFingerprintAsync(byte relative, CancellationToken token)
    {
        var frequency = await CivSocket.QueryAsync(new(RadioAddress, 0xE0, [0x25, relative], 5), token);
        if (!global::SkyRoof.IcomCivFrequencyCodec.TryDecode(frequency, out long hz))
            throw new InvalidDataException("Invalid split VFO frequency.");
        var mode = await CivSocket.QueryAsync(new(RadioAddress, 0xE0, [0x26, relative], 3), token);
        if (mode[1] > 1 || mode[2] > 3)
            throw new InvalidDataException("Invalid split VFO mode readback.");
        return new(hz, mode[0], mode[1], mode[2]);
    }

    private async Task<VfoPair> ReadVfoPairAsync(CancellationToken token) =>
        new(await ReadVfoFingerprintAsync(0, token), await ReadVfoFingerprintAsync(1, token));

    private Task SelectVfoAsync(byte vfo, CancellationToken token) =>
        _control.WriteAsync([0x07, vfo], token);

    private async Task VerifySplitSelectionAsync(VfoPair expected, CancellationToken token)
    {
        byte[] split = await CivSocket.QueryAsync(new(RadioAddress, 0xE0, [0x0F], 1), token);
        if (split[0] != 1 || await ReadVfoPairAsync(token) != expected)
            throw new IOException("Split VFO selection or frequency/mode readback mismatch.");
    }

    // CI-V 25/26 address the unselected VFO but 1B/16 do not. Snapshot
    // the pair before selecting A; the pair orientation identifies the
    // original RX VFO without changing either frequency or mode.
    private async Task<bool> SetSplitCtcssAsync(int tone, CancellationToken token)
    {
        if (await _readbacks.ReadPttAsync(token))
            throw new InvalidOperationException("Cannot switch split VFO while transmitting.");
        var before = await ReadVfoPairAsync(token);
        byte? original = before.Selected == before.Unselected ? ConfiguredSplitRxVfo() : null;
        token.ThrowIfCancellationRequested();
        _splitRecovery.Pending = new(before, original);

        // Once selection begins, finish the bounded CI-V transaction and
        // restore RX even if the caller cancels. The socket has per-command
        // deadlines and invalidates itself on an ambiguous/late response.
        var transaction = CancellationToken.None;
        try
        {
            if (original is null)
            {
                original = await IdentifySplitRxVfoAsync(before, transaction);
                _splitRecovery.Pending = new(before, original);
            }
            await SelectVfoAsync((byte)(1 - original.Value), transaction);
            await VerifySplitSelectionAsync(before.Reversed, transaction);
            if (await _readbacks.ReadPttAsync(transaction))
                throw new InvalidOperationException("Radio entered TX during split tone selection.");
            await WriteSelectedCtcssAsync(tone, transaction);
        }
        finally
        {
            if (original.HasValue)
            {
                await RestoreSplitRxVfoAsync(original.Value, before, transaction);
                _splitRecovery.Pending = null;
            }
        }
        token.ThrowIfCancellationRequested();
        return true;
    }

    private byte ConfiguredSplitRxVfo() => splitRxVfo?.Trim().ToUpperInvariant() switch
    {
        "A" => 0,
        "B" => 1,
        _ => throw new InvalidOperationException("Identical split VFO frequency/mode: specify the actual RX VFO (A or B) in Station hardware settings.")
    };

    private async Task<byte> IdentifySplitRxVfoAsync(VfoPair before, CancellationToken token)
    {
        try
        {
            await SelectVfoAsync(0, token);
            var selectedA = await ReadVfoPairAsync(token);
            if (selectedA == before) return 0;
            if (selectedA == before.Reversed) return 1;
        }
        catch (Exception error) when (error is IOException or TimeoutException)
        {
            throw new IOException("Cannot establish original split RX VFO after selecting A; inspect radio selection before TX.", error);
        }
        throw new IOException("Split VFO pair changed while identifying A/B; inspect radio selection before TX.");
    }

    private async Task RestoreSplitRxVfoAsync(byte original, VfoPair before, CancellationToken token)
    {
        try
        {
            await SelectVfoAsync(original, token);
            await VerifySplitSelectionAsync(before, token);
        }
        catch (Exception error) when (error is IOException or TimeoutException)
        {
            throw new IOException("Original split RX VFO restoration was not confirmed; inspect radio selection before TX.", error);
        }
    }
}
