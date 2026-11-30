using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

internal sealed record ExternalLogPage(long Cursor, IReadOnlyList<QsoRecord> Records, bool More);

internal interface IExternalLogProvider
{
    Task<ExternalLogPage> PullAsync(long cursor, CancellationToken token);
    Task<bool> PushAsync(QsoRecord record, CancellationToken token);
}
