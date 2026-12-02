using System.Text.Json;
using SkyRoof.Remote.Foundation.Digital;
using SkyRoof.Remote.SignalBus;

namespace SkyRoof.Remote.Station;

internal sealed partial class NativeAutoSession
{
    private async Task<IReadOnlyList<Ft4DecodedContact>?> ReceiveAsync(NamedSignalRing ring, long expected, long deadline)
    {
        var contacts = new List<Ft4DecodedContact>();
        bool observed = false;
        while (NativeAutoTransmitter.NowNs < deadline)
        {
            job.EnsureAuthorized();
            if (ring.StreamEpoch != resultEpoch) throw new InvalidOperationException("Native RX configuration changed during job.");
            while (ring.TryReadNext(cursor, out var frame) && frame is not null)
            {
                using var json = JsonDocument.Parse(frame.Payload);
                var root = json.RootElement;
                if (root.GetProperty("state").GetString() == "error")
                    throw new InvalidOperationException("Native RX error: " + root.GetProperty("error").GetString());
                if (!root.TryGetProperty("period", out var period) || !period.TryGetInt64(out long index) || index != expected)
                    continue;
                if (root.GetProperty("mode").GetString() != request.Mode || frame.StreamEpoch != resultEpoch)
                    throw new InvalidOperationException("Native RX mode/generation changed.");
                CheckSource(root);
                observed = true;
                contacts.AddRange(root.GetProperty("messages").EnumerateArray().Select(Q65AutoSession.ParseContact).OfType<Ft4DecodedContact>());
                if (request.Mode == "FT8") return contacts;
            }
            await Task.Delay(25, job.Token);
        }
        return observed ? contacts : null;
    }

    private void CheckSource(JsonElement root)
    {
        ulong epoch = root.GetProperty("sourceEpoch").GetUInt64();
        long generation = root.GetProperty("sourceGeneration").GetInt64();
        if ((sourceEpoch.HasValue && sourceEpoch.Value != epoch) ||
            (sourceGeneration.HasValue && sourceGeneration.Value != generation))
            throw new InvalidOperationException("Native RX source changed during automatic job.");
        sourceEpoch = epoch;
        sourceGeneration = generation;
    }
}
