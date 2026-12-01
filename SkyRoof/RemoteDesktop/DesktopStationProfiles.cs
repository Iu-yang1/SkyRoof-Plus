namespace SkyRoof.RemoteDesktop;

internal static class DesktopStationProfiles
{
    private static string Root(string? root) => root ?? Path.Combine(Path.GetDirectoryName(DesktopStationSettings.FileName) ?? throw new InvalidDataException("Invalid startup profile directory."), "StationProfiles");

    private static string ProfilePath(string name, string? root)
    {
        if (name.Length is < 1 or > 64 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            throw new InvalidDataException("Profile name must contain 1–64 ASCII letters, digits, hyphens or underscores.");
        return Path.Combine(Root(root), name + ".json");
    }

    internal static string[] List(string? root = null)
    {
        var folder = Root(root);
        return Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.json").Select(path => Path.GetFileNameWithoutExtension(path)).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray()
            : [];
    }

    internal static void Save(string name, DesktopStationSettings settings, string? root = null) =>
        settings.Save(ProfilePath(name, root));

    internal static DesktopStationSettings Load(string name, string? root = null)
    {
        var path = ProfilePath(name, root);
        if (!File.Exists(path)) throw new FileNotFoundException("Station profile not found.", path);
        return DesktopStationSettings.Load(path);
    }
}
