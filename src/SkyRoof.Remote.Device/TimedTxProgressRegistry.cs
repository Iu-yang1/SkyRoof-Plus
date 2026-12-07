using System.Collections.Concurrent;
using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Device;

// Read-only telemetry for the lifetime of an immediate waveform transaction.
// No CAT call and no acquisition of the device command gate.
internal sealed class TimedTxProgressRegistry
{
    private readonly ConcurrentDictionary<Guid, Entry> active = new();

    internal Guid Begin(TimedTxRequest request)
    {
        if (!Guid.TryParse(request.JobId, out var id) || id == Guid.Empty ||
            string.IsNullOrWhiteSpace(request.AuthorizedPrincipal) || request.Pcm16.Length < 2 ||
            request.Pcm16.Length % 2 != 0)
            throw new ArgumentException("Invalid waveform progress identity.");
        if (!active.TryAdd(id, new Entry(request.AuthorizedPrincipal, request.Pcm16.Length / 2)))
            throw new InvalidOperationException("Waveform job already active.");
        return id;
    }

    internal void Report(Guid id, string backend, long samples)
    {
        if (active.TryGetValue(id, out var entry)) entry.Report(backend, samples);
    }

    internal void End(Guid id) => active.TryRemove(id, out _);

    internal TimedTxProgress Read(TimedTxProgressRequest request)
    {
        if (!Guid.TryParse(request.JobId, out var id) || !active.TryGetValue(id, out var entry) ||
            !string.Equals(entry.Principal, request.AuthorizedPrincipal, StringComparison.Ordinal))
            throw new RpcException(new Status(StatusCode.NotFound, "Active waveform not found."));
        return entry.Snapshot(id);
    }

    private sealed class Entry(string principal, long total)
    {
        internal string Principal { get; } = principal;
        private long processed;
        private string backend = "";

        internal void Report(string nextBackend, long samples)
        {
            Interlocked.Exchange(ref processed, Math.Clamp(samples, 0, total));
            Volatile.Write(ref backend, nextBackend);
        }

        internal TimedTxProgress Snapshot(Guid id)
        {
            string source = Volatile.Read(ref backend);
            return new TimedTxProgress { JobId = id.ToString("N"), SourceSamples = total,
                ProcessedSourceSamples = Interlocked.Read(ref processed), PlaybackBackend = source,
                State = source.Length == 0 ? "preparing" : "playing" };
        }
    }
}
