using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SkyRoof.RemoteDesktop;

// The desktop and Host use the same optimistic revision and cross-process file lock.
internal static class StationConfigurationFile
{
    internal static string Revision(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    internal static JsonObject Parse(string text) =>
        JsonNode.Parse(text)?.AsObject() ?? throw new InvalidDataException("Invalid Supervisor configuration.");

    internal static void Save(string path, string expectedRevision, JsonObject document)
    {
        path = Path.GetFullPath(path);
        using var lease = new FileStream(path + ".edit.lock", FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        if (!string.Equals(Revision(File.ReadAllText(path)), expectedRevision, StringComparison.Ordinal))
            throw new StationConfigurationConflictException();
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, document, new JsonSerializerOptions { WriteIndented = true });
                file.Flush(true);
            }
            File.Replace(temporary, path, null);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}

internal sealed class StationConfigurationConflictException()
    : IOException("Configuration changed on disk. Reload before saving.") { }
