internal sealed partial class IcomLanCivWriteRadio
{
    private static readonly byte[] FrequencyA = [0, 0, 0x90, 0x45, 1];
    private static readonly byte[] FrequencyB = [0, 0, 0x65, 0x35, 4];
    private static readonly byte[] FmMode = [5, 0, 1];

    private async Task ReadPairAsync(byte selected, bool identical, CancellationToken token)
    {
        byte[] first = selected == 0 || identical ? FrequencyA : FrequencyB;
        byte[] second = selected == 1 || identical ? FrequencyA : FrequencyB;
        await ExchangeAsync([0x25, 0], [0x25, 0, .. first], token);
        await ExchangeAsync([0x26, 0], [0x26, 0, .. FmMode], token);
        await ExchangeAsync([0x25, 1], [0x25, 1, .. second], token);
        await ExchangeAsync([0x26, 1], [0x26, 1, .. FmMode], token);
    }

    private async Task SplitPrefixAsync(byte rx, bool identical, CancellationToken token)
    {
        await ExchangeAsync([0x16, 0x5A], [0x16, 0x5A, 0], token);
        await ExchangeAsync([7, 0xD0], [0xFB], token);
        await ExchangeAsync([0x0F], [0x0F, 1], token);
        await ExchangeAsync([0x1C, 0], [0x1C, 0, 0], token);
        await ReadPairAsync(rx, identical, token);
    }

    private async Task SplitSelectionAsync(byte selected, bool identical, CancellationToken token)
    {
        await ExchangeAsync([7, selected], [0xFB], token);
        await ExchangeAsync([0x0F], [0x0F, 1], token);
        await ReadPairAsync(selected, identical, token);
    }

    private async Task SplitToneCaseAsync(byte rx, bool identical, bool enabled, bool reject, CancellationToken token, bool failRestore = false)
    {
        await SplitPrefixAsync(rx, identical, token);
        if (!identical)
        {
            await ExchangeAsync([7, 0], [0xFB], token);
            await ReadPairAsync(0, false, token);
        }
        await SplitSelectionAsync((byte)(1 - rx), identical, token);
        await ExchangeAsync([0x1C, 0], [0x1C, 0, 0], token);
        if (enabled)
        {
            await ExchangeAsync([0x1B, 0, 0, 0x06, 0x70], reject ? [0xFA] : [0xFB], token);
            if (!reject)
                await ExchangeAsync([0x1B, 0], [0x1B, 0, 0, 0x06, 0x70], token);
        }
        if (!reject)
        {
            byte expected = enabled ? (byte)1 : (byte)0;
            await ExchangeAsync([0x16, 0x42, expected], [0xFB], token);
            await ExchangeAsync([0x16, 0x42], [0x16, 0x42, expected], token);
        }
        if (failRestore) await ExchangeAsync([7, rx], [0xFA], token);
        else await SplitSelectionAsync(rx, identical, token);
    }

    private async Task RunSplitToneCasesAsync(CancellationToken token)
    {
        await SplitToneCaseAsync(0, false, true, false, token);
        await SplitToneCaseAsync(1, false, false, false, token);
        await SplitToneCaseAsync(1, false, true, true, token);
        // Identical VFO fingerprints: no tone or selection write without
        // an explicit operator-supplied RX VFO identity.
        await SplitPrefixAsync(1, true, token);
        await SplitToneCaseAsync(1, true, true, false, token);
        await SplitToneCaseAsync(0, false, true, false, token, failRestore: true);
        await ExchangeAsync([0x1C, 0], [0x1C, 0, 0], token);
        await ExchangeAsync([0x16, 0x5A], [0x16, 0x5A, 0], token);
        await ExchangeAsync([7, 0xD0], [0xFB], token);
        await ExchangeAsync([0x0F], [0x0F, 1], token);
        await ReadPairAsync(1, false, token);
        await SplitSelectionAsync(0, false, token);
    }
}
