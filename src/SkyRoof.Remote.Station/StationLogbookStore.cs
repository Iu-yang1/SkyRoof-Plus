using Google.Protobuf;
using Grpc.Core;
using Microsoft.Data.Sqlite;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

internal sealed partial class StationLogbookStore
{
    private readonly string connectionString;
    internal StationLogbookStore(string directory)
    {
        Directory.CreateDirectory(directory);
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, "logbook.db"), Pooling = false
        }.ToString();
        using var db = Open();
        using var schema = db.CreateCommand();
        schema.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS qso (
                revision INTEGER PRIMARY KEY AUTOINCREMENT,
                id TEXT NOT NULL UNIQUE,
                utc INTEGER NOT NULL,
                call TEXT NOT NULL,
                payload BLOB NOT NULL
            );
            CREATE INDEX IF NOT EXISTS qso_utc_id ON qso(utc DESC, id ASC);
            CREATE TABLE IF NOT EXISTS metadata (key TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS external_links (
                peer TEXT NOT NULL, qso_id TEXT NOT NULL, remote_id INTEGER NOT NULL, baseline TEXT NOT NULL,
                PRIMARY KEY(peer,qso_id), UNIQUE(peer,remote_id)
            );
            CREATE TABLE IF NOT EXISTS external_delivered (
                peer TEXT NOT NULL, qso_id TEXT NOT NULL, PRIMARY KEY(peer,qso_id)
            );
            """;
        schema.ExecuteNonQuery();
        InitializeChanges(db);
        ImportLegacy(db, directory);
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(connectionString);
        try
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "PRAGMA synchronous=FULL; PRAGMA busy_timeout=5000;";
            command.ExecuteNonQuery();
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    internal QsoRecord Save(QsoRecord record)
    {
        using var db = Open();
        using var transaction = db.BeginTransaction();
        var result = Insert(db, transaction, record);
        transaction.Commit();
        return result;
    }

    private static QsoRecord Insert(SqliteConnection db, SqliteTransaction transaction, QsoRecord record)
    {
        using var lookup = db.CreateCommand();
        lookup.Transaction = transaction;
        lookup.CommandText = "SELECT payload FROM qso WHERE id=$id";
        lookup.Parameters.AddWithValue("$id", record.Id);
        if (lookup.ExecuteScalar() is byte[] payload)
        {
            if (IsDeleted(db, transaction, record.Id))
                throw new RpcException(new Status(StatusCode.AlreadyExists, "QSO ID was deleted; use a new ID for a new contact."));
            var prior = QsoRecord.Parser.ParseFrom(payload);
            if (!prior.Equals(record))
                throw new RpcException(new Status(StatusCode.AlreadyExists, "QSO ID already contains different data."));
            return prior;
        }
        using var insert = db.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = "INSERT INTO qso(id,utc,call,payload) VALUES($id,$utc,$call,$payload)";
        insert.Parameters.AddWithValue("$id", record.Id);
        insert.Parameters.AddWithValue("$utc", record.UtcMilliseconds);
        insert.Parameters.AddWithValue("$call", record.Call);
        insert.Parameters.AddWithValue("$payload", record.ToByteArray());
        insert.ExecuteNonQuery();
        return record;
    }

    private static void ImportLegacy(SqliteConnection db, string directory)
    {
        using var transaction = db.BeginTransaction();
        using var marker = db.CreateCommand();
        marker.Transaction = transaction;
        marker.CommandText = "SELECT value FROM metadata WHERE key='database_id'";
        if (marker.ExecuteScalar() is string) { transaction.Commit(); return; }
        foreach (string path in Directory.EnumerateFiles(directory, "*.json").Order(StringComparer.Ordinal))
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _)) continue;
            var record = JsonParser.Default.Parse<QsoRecord>(File.ReadAllText(path));
            if (record.Id != Path.GetFileNameWithoutExtension(path))
                throw new InvalidDataException("Legacy QSO filename and ID differ: " + path);
            Insert(db, transaction, record);
        }
        marker.CommandText = "INSERT INTO metadata(key,value) VALUES('database_id',$id)";
        marker.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("N"));
        marker.ExecuteNonQuery();
        transaction.Commit();
    }
}
