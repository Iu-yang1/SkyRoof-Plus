using SkyRoof.RemoteDesktop;

namespace SkyRoof.Remote.Host.Realtime;

internal sealed record HardwareConfigurationEdit(string Revision, string Process, string Key, string? Value);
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

    internal static HardwareConfigurationSnapshot Save(string path, HardwareConfigurationEdit edit)
    {
        if (edit.Process is null || edit.Key is null || !StationHardwareFields.Contains(edit.Process, edit.Key))
            throw new InvalidDataException("Unknown hardware configuration field.");
        string text = File.ReadAllText(path);
        if (StationConfigurationFile.Revision(text) != edit.Revision)
            throw new StationConfigurationConflictException();
        var document = StationConfigurationFile.Parse(text);
        StationConfigurationFields.SetEnvironment(document, edit.Process, edit.Key, edit.Value);
        StationConfigurationFile.Save(path, edit.Revision, document);
        return Read(path);
    }
}
