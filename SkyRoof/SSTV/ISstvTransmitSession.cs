namespace SkyRoof.SSTV;

internal interface ISstvTransmitSession : IDisposable
{
    bool RequiresPttVerification { get; }
    bool IsSending { get; }
    bool VerifyPreviousPttRelease();
    void RequestStop();
    Task SendWavAsync(string wavPath, string outputDeviceId, bool approved,
        Action<string>? status = null, CancellationToken cancellationToken = default);
}
