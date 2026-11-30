using System.Globalization;
using Google.Protobuf;
using Microsoft.Data.Sqlite;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

internal sealed partial class StationLogbookStore
{
    internal long ExternalCursor(string key)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT value FROM metadata WHERE key=$key";
        cmd.Parameters.AddWithValue("$key", key);
        return cmd.ExecuteScalar() is string value ? long.Parse(value, CultureInfo.InvariantCulture) : 0;
    }

    private static void SetExternalCursor(SqliteConnection db, SqliteTransaction tx, string key, long value)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO metadata(key,value) VALUES($key,$value) ON CONFLICT(key) DO UPDATE SET value=excluded.value";
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$value", value.ToString(CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
    }

    internal (int Added, int Matched) CommitExternalPull(WavelogSettings settings, ExternalLogPage page, CancellationToken token)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        int added = 0, matched = 0;
        foreach (var input in page.Records)
        {
            token.ThrowIfCancellationRequested();
            var record = StationLogbookService.Normalize(input);
            if (record.MyGrid.Length == 0 && settings.Grid.Length > 0) record.MyGrid = settings.Grid;
            if (!settings.Matches(record))
                throw new InvalidDataException("Wavelog station callsign/grid differs from configured profile.");
            var prior = FindExternalMatch(db, tx, record, settings);
            if (prior is null) { prior = Insert(db, tx, record); added++; }
            else matched++;
            MarkDelivered(db, tx, settings.Peer, prior.Id);
        }
        SetExternalCursor(db, tx, settings.Peer + ":pull", page.Cursor);
        tx.Commit();
        return (added, matched);
    }

    private static QsoRecord? FindExternalMatch(SqliteConnection db, SqliteTransaction tx, QsoRecord record, WavelogSettings settings)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT payload FROM qso WHERE id=$id OR (call=$call AND utc >= $start AND utc < $end)";
        cmd.Parameters.AddWithValue("$id", record.Id);
        cmd.Parameters.AddWithValue("$call", record.Call);
        long start = record.UtcMilliseconds / 1000 * 1000;
        cmd.Parameters.AddWithValue("$start", start);
        cmd.Parameters.AddWithValue("$end", start + 1000);
        using var reader = cmd.ExecuteReader();
        QsoRecord? match = null;
        while (reader.Read())
        {
            var prior = QsoRecord.Parser.ParseFrom((byte[])reader.GetValue(0));
            if (!settings.Matches(prior) || !SameContact(prior, record))
            {
                if (prior.Id == record.Id) throw new InvalidDataException("Wavelog QSO ID conflicts with Station contact.");
                continue;
            }
            if (match is not null) throw new InvalidDataException("Ambiguous Wavelog contact; reconcile Station duplicates before retry.");
            match = prior;
        }
        return match;
    }

    private static bool SameContact(QsoRecord a, QsoRecord b) =>
        a.UtcMilliseconds / 1000 == b.UtcMilliseconds / 1000 && a.Call == b.Call &&
        a.StationCall == b.StationCall && a.Band == b.Band && a.Satellite == b.Satellite &&
        (a.Submode.Length > 0 ? a.Submode : a.Mode) == (b.Submode.Length > 0 ? b.Submode : b.Mode);

    internal bool ExternalDelivered(string peer, string id)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM external_delivered WHERE peer=$peer AND qso_id=$id";
        cmd.Parameters.AddWithValue("$peer", peer);
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteScalar() is not null;
    }

    internal void CommitExternalPush(string peer, QsoSyncEntry entry, bool delivered)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        if (delivered) MarkDelivered(db, tx, peer, entry.Record.Id);
        SetExternalCursor(db, tx, peer + ":push", entry.Revision);
        tx.Commit();
    }

    private static void MarkDelivered(SqliteConnection db, SqliteTransaction tx, string peer, string id)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT OR IGNORE INTO external_delivered(peer,qso_id) VALUES($peer,$id)";
        cmd.Parameters.AddWithValue("$peer", peer);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }
}
