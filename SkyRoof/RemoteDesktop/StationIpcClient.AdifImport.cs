using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcClient
{
    internal static IReadOnlyList<QsoRecord> ParseAdif(string text, string fallbackStationCall) =>
        StationAdif.Parse(text, fallbackStationCall);

    public async Task<int> ImportAdifAsync(IReadOnlyList<QsoRecord> records, Action<int> progress, CancellationToken token)
    {
        int count = 0;
        foreach (var qso in records)
        {
            await SaveQsoAsync(qso, token);
            progress(++count);
        }
        return count;
    }
}
