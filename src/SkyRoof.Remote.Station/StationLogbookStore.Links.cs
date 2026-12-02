using System.Text.Json;
using Grpc.Core;
using Microsoft.Data.Sqlite;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

internal sealed record ExternalQsoLink(long RemoteId, Dictionary<string, string> Baseline);
internal sealed record LocalQsoSnapshot(QsoRecord Record, bool Deleted);

internal sealed partial class StationLogbookStore
{
    internal List<(long Revision, string Id)> ReconcilePage(string peer, long after, int limit)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT q.revision,q.id FROM qso q JOIN external_delivered d ON d.qso_id=q.id
            WHERE d.peer=$peer AND q.revision>$after ORDER BY q.revision LIMIT $limit
            """;
        cmd.Parameters.AddWithValue("$peer", peer);
        cmd.Parameters.AddWithValue("$after", after);
        cmd.Parameters.AddWithValue("$limit", limit);
        using var reader = cmd.ExecuteReader();
        var result = new List<(long,string)>();
        while (reader.Read()) result.Add((reader.GetInt64(0), reader.GetString(1)));
        return result;
    }

    internal void SaveReconcileCursor(string key, long revision)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        SetExternalCursor(db, tx, key, revision);
        tx.Commit();
    }

    internal LocalQsoSnapshot ReadSnapshot(string id)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT payload FROM qso WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", id);
        if (cmd.ExecuteScalar() is not byte[] payload)
            throw new RpcException(new Status(StatusCode.NotFound, "Station QSO ID not found."));
        return new(QsoRecord.Parser.ParseFrom(payload), IsDeleted(db, tx, id));
    }

    internal ExternalQsoLink? ReadLink(string peer, string id)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT remote_id,baseline FROM external_links WHERE peer=$peer AND qso_id=$id";
        cmd.Parameters.AddWithValue("$peer", peer);
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = cmd.ExecuteReader();
        return !reader.Read() ? null : new(reader.GetInt64(0),
            JsonSerializer.Deserialize<Dictionary<string,string>>(reader.GetString(1)) ??
                throw new InvalidDataException("Invalid external reconciliation baseline."));
    }

    internal void WriteLink(string peer, string id, long remoteId, Dictionary<string,string> baseline)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO external_links(peer,qso_id,remote_id,baseline) VALUES($peer,$id,$remote,$baseline)
            ON CONFLICT(peer,qso_id) DO UPDATE SET baseline=excluded.baseline
            WHERE external_links.remote_id=excluded.remote_id
            """;
        cmd.Parameters.AddWithValue("$peer", peer);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$remote", remoteId);
        cmd.Parameters.AddWithValue("$baseline", JsonSerializer.Serialize(baseline));
        if (cmd.ExecuteNonQuery() != 1)
            throw new InvalidDataException("QSO already bound to another external ID.");
        MarkDelivered(db, tx, peer, id);
        tx.Commit();
    }

    internal void AssertRemoteLinkAvailable(string peer, string id, long remoteId)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT qso_id FROM external_links WHERE peer=$peer AND remote_id=$remote";
        cmd.Parameters.AddWithValue("$peer", peer);
        cmd.Parameters.AddWithValue("$remote", remoteId);
        if (cmd.ExecuteScalar() is string existing && existing != id)
            throw new InvalidDataException("Remote QSO already bound to another Station record.");
    }
}
