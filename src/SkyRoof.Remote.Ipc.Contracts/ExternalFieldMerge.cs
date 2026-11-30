namespace SkyRoof.Remote.Ipc;

// Three-way merge only for fields explicitly exposed by both systems.
public static class ExternalFieldMerge
{
    public static IReadOnlyList<ExternalFieldDifference> Differences(
        IReadOnlyDictionary<string,string> local, IReadOnlyDictionary<string,string> remote,
        IReadOnlyDictionary<string,string>? baseline)
    {
        var result = new List<ExternalFieldDifference>();
        foreach (var field in remote.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (!local.TryGetValue(field.Key, out string? value) || value == field.Value) continue;
            bool conflict = baseline is null || !baseline.TryGetValue(field.Key, out string? old) ||
                (value != old && field.Value != old);
            result.Add(new ExternalFieldDifference { Field = field.Key, LocalValue = value,
                RemoteValue = field.Value, Conflict = conflict });
        }
        return result;
    }
}
