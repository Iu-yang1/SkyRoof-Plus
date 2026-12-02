using Grpc.Core;
using Microsoft.Data.Sqlite;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

internal sealed partial class StationLogbookStore
{
    internal List<QsoRecord> Search(QsoSearch query, int limit, CancellationToken ct)
    {
        using var db = Open();
        long beforeUtc = long.MaxValue;
        if (query.BeforeId.Length > 0)
        {
            using var cursor = db.CreateCommand();
            cursor.CommandText = "SELECT utc FROM qso WHERE id=$id";
            cursor.Parameters.AddWithValue("$id", query.BeforeId);
            if (cursor.ExecuteScalar() is not long utc)
                throw new RpcException(new Status(StatusCode.InvalidArgument, "Unknown logbook cursor."));
            beforeUtc = utc;
        }
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT payload FROM qso
            WHERE NOT EXISTS (SELECT 1 FROM qso_deleted d WHERE d.id=qso.id)
              AND ($from=0 OR utc >= $from) AND ($to=0 OR utc <= $to)
              AND ($call='' OR instr(call,$call)>0)
              AND (utc < $before OR (utc=$before AND id>$id))
            ORDER BY utc DESC,id ASC LIMIT $limit
            """;
        command.Parameters.AddWithValue("$from", query.FromUtcMilliseconds);
        command.Parameters.AddWithValue("$to", query.ToUtcMilliseconds);
        command.Parameters.AddWithValue("$call", query.Call.Trim().ToUpperInvariant());
        command.Parameters.AddWithValue("$before", beforeUtc);
        command.Parameters.AddWithValue("$id", query.BeforeId);
        command.Parameters.AddWithValue("$limit", limit + 1);
        using var reader = command.ExecuteReader();
        var result = new List<QsoRecord>();
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            result.Add(QsoRecord.Parser.ParseFrom((byte[])reader.GetValue(0)));
        }
        return result;
    }

    internal QsoSyncResult Sync(QsoSyncRequest request, bool additionsOnly = false)
    {
        if (request.AfterRevision < 0)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Negative sync revision."));
        using var db = Open();
        using var identity = db.CreateCommand();
        identity.CommandText = "SELECT value FROM metadata WHERE key='database_id'";
        string id = identity.ExecuteScalar() as string ?? throw new InvalidDataException("Missing logbook database ID.");
        if ((request.AfterRevision > 0 || request.DatabaseId.Length > 0) && request.DatabaseId != id)
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "Logbook identity changed; restart synchronization."));
        int limit = Math.Clamp(request.Limit == 0 ? 100 : request.Limit, 1, 200);
        using var command = db.CreateCommand();
        command.CommandText = additionsOnly
            ? "SELECT revision,payload,0 FROM qso WHERE revision>$after AND NOT EXISTS (SELECT 1 FROM qso_deleted d WHERE d.id=qso.id) ORDER BY revision LIMIT $limit"
            : "SELECT revision,payload,deleted FROM qso_changes WHERE revision>$after ORDER BY revision LIMIT $limit";
        command.Parameters.AddWithValue("$after", request.AfterRevision);
        command.Parameters.AddWithValue("$limit", limit + 1);
        var result = new QsoSyncResult { DatabaseId = id, NextRevision = request.AfterRevision };
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (result.Entries.Count == limit) { result.HasMore = true; break; }
            result.NextRevision = reader.GetInt64(0);
            result.Entries.Add(new QsoSyncEntry { Revision = result.NextRevision,
                Record = QsoRecord.Parser.ParseFrom((byte[])reader.GetValue(1)), Deleted = reader.GetInt64(2) != 0 });
        }
        return result;
    }
}
