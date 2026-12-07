using Google.Protobuf;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcClient
{
    private StationSstvLibrary.StationSstvLibraryClient SstvLibrary => new(channel);
    public Task<SstvLibraryList> ListSstvLibraryAsync(CancellationToken token) =>
        SstvLibrary.ListAsync(new(), deadline: DateTime.UtcNow.AddSeconds(60), cancellationToken: token).ResponseAsync;
    public Task<SstvLibraryStored> GetSstvLibraryAsync(string id, CancellationToken token) =>
        SstvLibrary.GetAsync(new() { Id = id }, deadline: DateTime.UtcNow.AddSeconds(60), cancellationToken: token).ResponseAsync;
    public Task<SstvLibraryEntry> SaveSstvLibraryAsync(byte[] data, CancellationToken token) =>
        SstvLibrary.SaveAsync(new() { ExchangeJson = ByteString.CopyFrom(data) },
            deadline: DateTime.UtcNow.AddSeconds(60), cancellationToken: token).ResponseAsync;
    public Task<SstvLibraryEntry> DeleteSstvLibraryAsync(string id, CancellationToken token) =>
        SstvLibrary.DeleteAsync(new() { Id = id }, deadline: DateTime.UtcNow.AddSeconds(60), cancellationToken: token).ResponseAsync;
}
