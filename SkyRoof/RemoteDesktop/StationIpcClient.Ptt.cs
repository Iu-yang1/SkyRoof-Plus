using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcClient
{
    public Task<DeviceSnapshot> ManualPttAsync(DeviceOperation operation, string transaction, CancellationToken token, string audioSource = "") =>
        cat.ExecuteAsync(new DeviceCommand
        {
            Operation = operation, TransactionId = transaction, SessionId = session, AudioSource = audioSource
        }, deadline: DateTime.UtcNow.AddSeconds(5), cancellationToken: token).ResponseAsync;

    public bool OwnsPtt(DeviceSnapshot snapshot, string transaction) =>
        snapshot.ActualPtt && snapshot.ActiveSessionId == session &&
        snapshot.ActiveTransactionId == transaction;

    public Task<DeviceSnapshot> ReleaseSessionAsync(CancellationToken token) =>
        cat.ReleaseSessionAsync(new DeviceReleaseSessionRequest { SessionId = session },
            deadline: DateTime.UtcNow.AddSeconds(5), cancellationToken: token).ResponseAsync;
}
