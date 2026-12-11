internal sealed partial class IcomLanCivWriteRadio
{
    public async Task RunIc705Async(CancellationToken ct)
    {
        await HandshakeAsync(ct);
        await ExchangeAsync([0x14, 1, 1, 0x28], [0xFB], ct);
        await ExchangeAsync([0x14, 1], [0x14, 1, 1, 0x28], ct);
        await ExchangeAsync([0x1A, 5, 1, 0x17, 2, 0x55], [0xFB], ct);
        await ExchangeAsync([0x1A, 5, 1, 0x17], [0x1A, 5, 1, 0x17, 2, 0x55], ct);
        await ExchangeAsync([0x1A, 5, 1, 0x18, 3], [0xFB], ct);
        await ExchangeAsync([0x1A, 5, 1, 0x18], [0x1A, 5, 1, 0x18, 3], ct);
        await ExchangeAsync([0x1A, 5, 1, 0x19, 3], [0xFB], ct);
        await ExchangeAsync([0x1A, 5, 1, 0x19], [0x1A, 5, 1, 0x19, 3], ct);
        await ExchangeAsync([0x0F], [0x0F, 0], ct);
        await ExchangeAsync([0x1C, 0, 1], [0xFB], ct);
        await ExchangeAsync([0x1C, 0], [0x1C, 0, 1], ct);
        await ReceiveCommandAsync([0x14, 1], ct);

        // Keep the simulated hardware in TX while the old CI-V session expires.
        await HandshakeAsync(ct);
        await ExchangeAsync([0x1C, 0], [0x1C, 0, 1], ct);
        await ExchangeAsync([0x1C, 0, 0], [0xFB], ct);
        await ExchangeAsync([0x1C, 0], [0x1C, 0, 0], ct);
        await ExchangeAsync([0x14, 1, 1, 0x30], [0xFB], ct);
        await ExchangeAsync([0x14, 1], [0x14, 1, 1, 0x31], ct);
        await ExchangeAsync([0x14, 1], [0x14, 1, 1, 0x31], ct);
    }
}
