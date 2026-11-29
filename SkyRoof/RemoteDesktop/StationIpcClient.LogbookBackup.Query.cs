using Microsoft.Data.Sqlite;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class LogbookBackup
{
    internal static LogbookBackup OpenExisting(string path)
    {
        path = Path.GetFullPath(path);
        const string suffix = ".skyroof-log.db";
        string name = Path.GetFileName(path);
        if (!File.Exists(path) || !name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose an existing SkyRoof logbook backup.");
        return new LogbookBackup(Path.GetDirectoryName(path) ?? throw new InvalidDataException("Missing backup folder."),
            name[..^suffix.Length], initialize: false);
    }

    internal QsoSearchResult Search(QsoSearch query)
    {
        using var db = Open();
        long before = long.MaxValue;
        if (query.BeforeId.Length != 0)
        {
            using var cursor = db.CreateCommand();
            cursor.CommandText = "SELECT utc FROM records WHERE id=$id";
            cursor.Parameters.AddWithValue("$id", query.BeforeId);
            if (cursor.ExecuteScalar() is not long utc) throw new InvalidDataException("Unknown local logbook cursor.");
            before = utc;
        }
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT payload FROM records
            WHERE ($call='' OR instr(call,$call)>0) AND ($from=0 OR utc >= $from) AND ($to=0 OR utc <= $to)
              AND (utc < $before OR (utc=$before AND id>$id))
            ORDER BY utc DESC,id ASC LIMIT $limit
            """;
        int limit = Math.Clamp(query.Limit == 0 ? 100 : query.Limit, 1, 1000);
        cmd.Parameters.AddWithValue("$call", query.Call.Trim().ToUpperInvariant());
        cmd.Parameters.AddWithValue("$from", query.FromUtcMilliseconds);
        cmd.Parameters.AddWithValue("$to", query.ToUtcMilliseconds);
        cmd.Parameters.AddWithValue("$before", before);
        cmd.Parameters.AddWithValue("$id", query.BeforeId);
        cmd.Parameters.AddWithValue("$limit", limit + 1);
        using var reader = cmd.ExecuteReader();
        var result = new QsoSearchResult();
        while (reader.Read())
        {
            if (result.Records.Count == limit)
            { result.NextBeforeId = result.Records[^1].Id; break; }
            result.Records.Add(QsoRecord.Parser.ParseFrom((byte[])reader.GetValue(0)));
        }
        return result;
    }
}
