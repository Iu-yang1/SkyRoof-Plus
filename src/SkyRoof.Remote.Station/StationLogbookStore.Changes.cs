using Google.Protobuf;
using Grpc.Core;
using Microsoft.Data.Sqlite;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

internal sealed partial class StationLogbookStore
{
    private static void InitializeChanges(SqliteConnection db)
    {
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS qso_deleted (id TEXT PRIMARY KEY);
            CREATE TABLE IF NOT EXISTS qso_changes (
                revision INTEGER PRIMARY KEY AUTOINCREMENT,
                payload BLOB NOT NULL, deleted INTEGER NOT NULL
            );
            INSERT INTO qso_changes(revision,payload,deleted)
                SELECT revision,payload,0 FROM qso WHERE NOT EXISTS
                (SELECT 1 FROM metadata WHERE key='changes_v1');
            INSERT OR IGNORE INTO metadata(key,value) VALUES('changes_v1','1');
            CREATE TRIGGER IF NOT EXISTS qso_change_insert AFTER INSERT ON qso
                BEGIN INSERT INTO qso_changes(payload,deleted) VALUES(NEW.payload,0); END;
            CREATE TRIGGER IF NOT EXISTS qso_change_update AFTER UPDATE ON qso
                BEGIN INSERT INTO qso_changes(payload,deleted) VALUES(NEW.payload,0); END;
            CREATE TRIGGER IF NOT EXISTS qso_change_delete AFTER INSERT ON qso_deleted
                BEGIN INSERT INTO qso_changes(payload,deleted) SELECT payload,1 FROM qso WHERE id=NEW.id; END;
            """;
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    private static bool IsDeleted(SqliteConnection db, SqliteTransaction tx, string id)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT 1 FROM qso_deleted WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteScalar() is not null;
    }

    internal QsoMutationResult Mutate(QsoRecord expected, QsoRecord? replacement)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var read = db.CreateCommand();
        read.Transaction = tx;
        read.CommandText = "SELECT payload FROM qso WHERE id=$id";
        read.Parameters.AddWithValue("$id", expected.Id);
        if (read.ExecuteScalar() is not byte[] payload)
            throw new RpcException(new Status(StatusCode.NotFound, "Unknown QSO ID."));
        var current = QsoRecord.Parser.ParseFrom(payload);
        bool deleted = IsDeleted(db, tx, expected.Id);
        if (deleted && replacement is null && current.Equals(expected))
            return new QsoMutationResult { Record = current, Deleted = true };
        if (!deleted && replacement is not null && current.Equals(replacement))
            return new QsoMutationResult { Record = current };
        if (deleted || !current.Equals(expected))
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "QSO changed since it was loaded; reload before editing."));
        using var write = db.CreateCommand();
        write.Transaction = tx;
        write.Parameters.AddWithValue("$id", expected.Id);
        if (replacement is null)
            write.CommandText = "INSERT INTO qso_deleted(id) VALUES($id)";
        else
        {
            write.CommandText = "UPDATE qso SET utc=$utc,call=$call,payload=$payload WHERE id=$id";
            write.Parameters.AddWithValue("$utc", replacement.UtcMilliseconds);
            write.Parameters.AddWithValue("$call", replacement.Call);
            write.Parameters.AddWithValue("$payload", replacement.ToByteArray());
        }
        write.ExecuteNonQuery();
        tx.Commit();
        return new QsoMutationResult { Record = replacement ?? current, Deleted = replacement is null };
    }
}
