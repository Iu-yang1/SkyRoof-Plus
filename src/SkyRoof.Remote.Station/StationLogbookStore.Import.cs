using Microsoft.Data.Sqlite;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

internal sealed partial class StationLogbookStore
{
    internal void Import(IEnumerable<QsoRecord> records, CancellationToken token)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        foreach (var record in records)
        {
            token.ThrowIfCancellationRequested();
            Insert(db, tx, record);
        }
        tx.Commit();
    }
}
