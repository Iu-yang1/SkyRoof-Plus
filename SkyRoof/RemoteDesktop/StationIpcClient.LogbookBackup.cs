using Google.Protobuf;
using Microsoft.Data.Sqlite;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

// A local, read-only replica of a single Station database. Only the
// synchronization transaction writes this file; it never mutates the Station.
internal sealed partial class LogbookBackup
{
    private readonly string connectionString;
    private readonly string databaseId;
    internal string FilePath { get; }

    internal LogbookBackup(string directory, string databaseId, bool initialize = true)
    {
        if (!Guid.TryParseExact(databaseId, "N", out _))
            throw new InvalidDataException("Invalid logbook database identity.");
        this.databaseId = databaseId;
        Directory.CreateDirectory(directory);
        FilePath = Path.Combine(directory, databaseId + ".skyroof-log.db");
        connectionString = new SqliteConnectionStringBuilder { DataSource = FilePath, Pooling = false, Mode = initialize ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite }.ToString();
        using var db = Open();
        if (!initialize) { ReadCheckpoint(db, null); return; }
        using var command = db.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS records (
                revision INTEGER PRIMARY KEY, id TEXT NOT NULL UNIQUE, utc INTEGER NOT NULL, call TEXT NOT NULL, payload BLOB NOT NULL
            );
            CREATE TABLE IF NOT EXISTS checkpoint (id INTEGER PRIMARY KEY CHECK(id=1), database_id TEXT NOT NULL, revision INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS records_utc ON records(utc DESC, id);
            INSERT OR IGNORE INTO checkpoint(id,database_id,revision) VALUES(1,$database,0);
            """;
        command.Parameters.AddWithValue("$database", databaseId);
        command.ExecuteNonQuery();
        ReadCheckpoint(db, null);
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(connectionString);
        try
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "PRAGMA synchronous=FULL; PRAGMA busy_timeout=5000;";
            cmd.ExecuteNonQuery();
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    private long ReadCheckpoint(SqliteConnection db, SqliteTransaction? tx)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT database_id,revision FROM checkpoint WHERE id=1";
        using var reader = cmd.ExecuteReader();
        if (!reader.Read() || reader.GetString(0) != databaseId)
            throw new InvalidDataException("Local backup belongs to a different logbook.");
        return reader.GetInt64(1);
    }

    internal long Revision
    {
        get { using var db = Open(); return ReadCheckpoint(db, null); }
    }

    internal async Task<long> SynchronizeAsync(IStationClient client, IProgress<long>? progress, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            long revision = Revision;
            var page = await client.SyncQsoAsync(new QsoSyncRequest { DatabaseId = databaseId, AfterRevision = revision, Limit = 100 }, token);
            token.ThrowIfCancellationRequested();
            CommitPage(revision, page);
            progress?.Report(page.NextRevision);
            if (!page.HasMore) return page.NextRevision;
        }
    }

    internal void CommitPage(long prior, QsoSyncResult page)
    {
        if (page.DatabaseId != databaseId) throw new InvalidDataException("Logbook identity changed during sync.");
        using var db = Open();
        using var tx = db.BeginTransaction();
        if (ReadCheckpoint(db, tx) != prior) throw new InvalidOperationException("Another sync updated the backup; retry.");
        long current = prior;
        foreach (var entry in page.Entries)
        {
            if (entry.Revision <= current || entry.Record is null || !Guid.TryParseExact(entry.Record.Id, "N", out _))
                throw new InvalidDataException("Invalid ordered logbook change.");
            Insert(db, tx, entry);
            current = entry.Revision;
        }
        if (current != page.NextRevision || (page.HasMore && current == prior))
            throw new InvalidDataException("Invalid logbook sync checkpoint.");
        using var update = db.CreateCommand();
        update.Transaction = tx;
        update.CommandText = "UPDATE checkpoint SET revision=$revision WHERE id=1";
        update.Parameters.AddWithValue("$revision", current);
        update.ExecuteNonQuery();
        tx.Commit();
    }

    private static void Insert(SqliteConnection db, SqliteTransaction tx, QsoSyncEntry entry)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        if (entry.Deleted)
        {
            cmd.CommandText = "DELETE FROM records WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", entry.Record.Id);
            cmd.ExecuteNonQuery();
            return;
        }
        cmd.CommandText = """
            INSERT INTO records(revision,id,utc,call,payload) VALUES($revision,$id,$utc,$call,$payload)
            ON CONFLICT(id) DO UPDATE SET revision=excluded.revision,utc=excluded.utc,call=excluded.call,payload=excluded.payload
            """;
        cmd.Parameters.AddWithValue("$revision", entry.Revision);
        cmd.Parameters.AddWithValue("$id", entry.Record.Id);
        cmd.Parameters.AddWithValue("$utc", entry.Record.UtcMilliseconds);
        cmd.Parameters.AddWithValue("$call", entry.Record.Call);
        cmd.Parameters.AddWithValue("$payload", entry.Record.ToByteArray());
        cmd.ExecuteNonQuery();
    }
}
