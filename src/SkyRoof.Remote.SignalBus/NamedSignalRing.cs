using System.IO.MemoryMappedFiles;
using System.Threading;

namespace SkyRoof.Remote.SignalBus;

// SBS1 remains the default; SBS2 uses an opt-in sequence-validated reader path.
public sealed partial class NamedSignalRing : IDisposable
{
    private const uint Magic = 0x31534253; // SBS1, little endian
    private const int Version = 1;
    private const int HeaderBytes = 64;
    private const int FrameHeaderBytes = 48;

    private readonly MemoryMappedFile _mapping;
    private readonly MemoryMappedViewAccessor _view;
    private readonly Mutex _mutex;
    private readonly int _slots;
    private readonly int _payloadCapacity;
    private readonly int _stride;
    private readonly bool _v2;

    public NamedSignalRing(string name, int slots, int payloadCapacity, ulong initialEpoch = 0)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Named memory mappings require Windows in P1.");
        if (string.IsNullOrWhiteSpace(name) || slots < 2 || payloadCapacity < 1)
            throw new ArgumentException("Invalid ring geometry.");
        _slots = slots;
        _payloadCapacity = payloadCapacity;
        _v2 = Environment.GetEnvironmentVariable("SKYROOF_SIGNALBUS_PROTOCOL") == "2";
        if (_v2 && !Environment.Is64BitProcess) throw new PlatformNotSupportedException("SBS2 requires a 64-bit process.");
        if (_v2) name += "_v2";
        _stride = _v2 ? checked((FrameHeaderBytes + payloadCapacity + 7) & ~7) : checked(FrameHeaderBytes + payloadCapacity);
        var capacity = checked(HeaderBytes + (long)slots * _stride);
        var global = string.Equals(Environment.GetEnvironmentVariable("SKYROOF_SIGNALBUS_SCOPE"),
            "global", StringComparison.OrdinalIgnoreCase);
        var objects = global
            ? GlobalSignalRingObjects.Open(name, capacity, initialEpoch != 0)
            : OpenLocal(name, capacity);
        _mapping = objects.Mapping;
        _mutex = objects.Mutex;
        try
        {
            _view = _mapping.CreateViewAccessor(0, capacity,
                global && initialEpoch == 0 ? MemoryMappedFileAccess.Read : MemoryMappedFileAccess.ReadWrite);
        }
        catch
        {
            _mapping.Dispose();
            _mutex.Dispose();
            throw;
        }
        try
        {
            if (_v2) OpenV2Pointer();
            if (initialEpoch != 0) ResetEpoch(initialEpoch);
            else if (_v2) { if (!TryHeaderV2(out _)) throw new InvalidDataException("SBS2 producer not ready."); }
            else Locked(() =>
            {
                ValidateHeader();
                return true;
            });
        }
        catch
        {
            // A WSS reader may connect before the Media process creates the ring.
            // Failed opens must not retain named mapping, view or mutex handles.
            ReleaseV2Pointer();
            _mutex.Dispose();
            _view.Dispose();
            _mapping.Dispose();
            throw;
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static (MemoryMappedFile Mapping, Mutex Mutex) OpenLocal(string name, long capacity)
    {
        var mapping = MemoryMappedFile.CreateOrOpen("Local\\SkyRoofRemoteBus_" + name,
            capacity, MemoryMappedFileAccess.ReadWrite);
        try { return (mapping, new Mutex(false, "Local\\SkyRoofRemoteBusLock_" + name)); }
        catch { mapping.Dispose(); throw; }
    }

    public ulong StreamEpoch => _v2 ? ReadEpochV2() : Locked(() => _view.ReadUInt64(8));
    public int SlotCount => _slots;
    public int MaxPayloadBytes => _payloadCapacity;

    public void ResetEpoch(ulong epoch)
    {
        if (epoch == 0) throw new ArgumentOutOfRangeException(nameof(epoch));
        if (_v2) { ResetV2(epoch); return; }
        Locked(() =>
        {
            _view.Write(0, Magic);
            _view.Write(4, Version);
            _view.Write(8, epoch);
            _view.Write(16, -1L);
            _view.Write(24, _slots);
            _view.Write(28, _payloadCapacity);
            return true;
        });
    }

    private void ValidateHeader()
    {
        if (_view.ReadUInt32(0) != Magic || _view.ReadInt32(4) != Version
            || _view.ReadInt32(24) != _slots || _view.ReadInt32(28) != _payloadCapacity)
            throw new InvalidDataException("Incompatible or uninitialized signal ring.");
    }

    private void Acquire()
    {
        try
        {
            if (!_mutex.WaitOne(TimeSpan.FromSeconds(2)))
                throw new InvalidDataException("Signal ring lock timed out.");
        }
        catch (AbandonedMutexException) { /* The published sequence is written last. */ }
    }

    private T Locked<T>(Func<T> action)
    {
        Acquire();
        try { return action(); }
        finally { _mutex.ReleaseMutex(); }
    }

    private long SlotStart(long sequence) => HeaderBytes + (sequence % _slots) * (long)_stride;

    public void Dispose()
    {
        ReleaseV2Pointer();
        _view.Dispose();
        _mapping.Dispose();
        _mutex.Dispose();
    }
}
