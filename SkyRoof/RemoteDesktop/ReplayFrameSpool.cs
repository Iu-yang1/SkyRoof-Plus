using System.Text;

namespace SkyRoof.RemoteDesktop;

/// <summary>Raw JSON lines are cached on disk, not duplicated in the virtual list's managed heap.
/// A lightweight offset/length index permits every historical row to be reopened.</summary>
internal sealed class ReplayFrameSpool : IDisposable
{
    private FileStream? _file;
    private FileStream Stream => _file ??= new FileStream(Path.Combine(Path.GetTempPath(), "skyroof-frames-" + Guid.NewGuid().ToString("N") + ".cache"),
        FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 64 * 1024, FileOptions.DeleteOnClose);

    internal (long Offset, int Length) Append(string line)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(line);
        var stream = Stream;
        stream.Position = stream.Length;
        long offset = stream.Position;
        stream.Write(bytes);
        return (offset, bytes.Length);
    }

    internal string Read((long Offset, int Length) location)
    {
        var stream = Stream;
        stream.Position = location.Offset;
        byte[] bytes = new byte[location.Length];
        stream.ReadExactly(bytes);
        return Encoding.UTF8.GetString(bytes);
    }

    internal void Clear()
    {
        _file?.Dispose();
        _file = null;
    }

    public void Dispose() => Clear();
}
