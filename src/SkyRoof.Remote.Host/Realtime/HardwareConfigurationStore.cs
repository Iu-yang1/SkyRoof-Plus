using SkyRoof.RemoteDesktop;

namespace SkyRoof.Remote.Host.Realtime;

internal sealed record HardwareConfigurationEdit(string Revision, string Process, string Key, string? Value);
internal sealed record HardwareFieldEdit(string Process, string Key, string? Value);
internal sealed record HardwareConfigurationBatch(string Revision, HardwareFieldEdit[] Edits);
internal sealed record HardwareField(string Process, string Key, string? Value, bool Secret, bool Configured);
internal sealed record HardwareConfigurationSnapshot(string Revision, IReadOnlyList<HardwareField> Fields, bool RestartRequired);

internal static class HardwareConfigurationStore
{
    internal static HardwareConfigurationSnapshot Read(string path)
    {
        string text = File.ReadAllText(path);
        var document = StationConfigurationFile.Parse(text);
        var fields = new List<HardwareField>();
        foreach (var (process, keys) in StationHardwareFields.Fields)
        {
            var environment = StationConfigurationFields.ReadEnvironment(document, process);
            foreach (var key in keys)
            {
                bool secret = StationHardwareFields.IsSecret(key);
                var value = environment[key]?.GetValue<string>();
                fields.Add(new(process, key, secret ? null : value, secret, value is not null));
            }
        }
        return new(StationConfigurationFile.Revision(text), fields, true);
    }

    internal static HardwareConfigurationSnapshot Save(string path, HardwareConfigurationEdit edit) =>
        SaveBatch(path, new(edit.Revision, [new(edit.Process, edit.Key, edit.Value)]));

    internal static HardwareConfigurationSnapshot SaveBatch(string path, HardwareConfigurationBatch batch)
    {
        if (batch.Edits is not { Length: > 0 }) throw new InvalidDataException("Select hardware changes.");
        string text = File.ReadAllText(path);
        if (StationConfigurationFile.Revision(text) != batch.Revision)
            throw new StationConfigurationConflictException();
        var document = StationConfigurationFile.Parse(text);
        var seen = new HashSet<(string, string)>();
        foreach (var edit in batch.Edits)
        {
            if (edit is null || edit.Process is null || edit.Key is null ||
                !StationHardwareFields.Contains(edit.Process, edit.Key) || !seen.Add((edit.Process, edit.Key)))
                throw new InvalidDataException("Unknown or duplicate hardware configuration field.");
            StationConfigurationFields.SetEnvironment(document, edit.Process, edit.Key, edit.Value, deferLimits: true);
        }
        StationHardwareFields.ValidateFinalLimits(document);
        StationConfigurationFile.Save(path, batch.Revision, document);
        return Read(path);
    }
}
