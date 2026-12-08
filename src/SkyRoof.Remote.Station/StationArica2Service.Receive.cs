using Google.Protobuf;
using Grpc.Core;
using SkyRoof.Remote.Ipc;
using SkyRoof.Telemetry;
using System.Text.Json;
using System.Threading.Channels;

namespace SkyRoof.Remote.Station;

public sealed partial class Arica2StationRuntime
{
    private async Task<(DateTimeOffset End, long Generation)> WaitForBeaconAsync(string job, CancellationToken token)
    {
        long generation;
        lock (sync) generation = kissGeneration;
        var deadline = DateTimeOffset.UtcNow.AddSeconds(40);
        while (DateTimeOffset.UtcNow < deadline)
        {
            token.ThrowIfCancellationRequested();
            lock (sync)
            {
                if (generation != kissGeneration) throw new InvalidOperationException("Beacon wait cancelled.");
                if (beaconJob == job && beaconWindowEnd > DateTimeOffset.UtcNow.AddSeconds(5))
                    return (beaconWindowEnd, generation);
            }
            await Task.Delay(100, token);
        }
        throw new TimeoutException("No identified ARICA-2 CW receive window observed.");
    }

    private async Task BeaconLoopAsync(CancellationToken token)
    {
        await foreach (var frame in StationSignalService.ReadFramesAsync(StationSignalKind.StationSignalCw, token))
        {
            try
            {
                using var document = JsonDocument.Parse(frame.Payload.ToByteArray());
                var root = document.RootElement;
                var utc = DateTimeOffset.FromUnixTimeMilliseconds(frame.SampleEndUtcMilliseconds);
                if (DateTimeOffset.UtcNow - utc > TimeSpan.FromSeconds(2)) continue;
                var job = await tracking.GetStatusAsync(token);
                lock (sync)
                {
                    string session = root.TryGetProperty("sessionId", out var sid) ? sid.GetString() ?? "" : "";
                    if (!job.Running || job.Latest?.NoradNumber != 68796 ||
                        session.Length == 0 || job.JobId != beaconJob || session != beaconSession)
                    {
                        beacon.Reset(); beaconLane = ""; beaconWindowEnd = beaconLastTone = default;
                        beaconJob = job.JobId; beaconSession = session;
                    }
                    if (!job.Running || job.Latest?.NoradNumber != 68796 || session.Length == 0 ||
                        !root.TryGetProperty("tracks", out var tracks) || !root.TryGetProperty("transcripts", out var transcripts)) continue;
                    foreach (var transcript in transcripts.EnumerateArray())
                    {
                        if (!transcript.TryGetProperty("committedText", out var committed) ||
                            !System.Text.RegularExpressions.Regex.IsMatch(committed.GetString() ?? "", @"\bJS1YSD\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) continue;
                        if (transcript.TryGetProperty("trackId", out var trackId))
                            beaconLane = trackId.ToString();
                    }
                    if (beaconLane.Length == 0) continue;
                    bool tone = false;
                    foreach (var track in tracks.EnumerateArray())
                    {
                        if (track.GetProperty("id").ToString() != beaconLane ||
                            track.GetProperty("keying").GetString() != "Verified") continue;
                        if (track.TryGetProperty("lastSeenUtc", out var seen) && seen.TryGetDateTimeOffset(out var last) &&
                            last > beaconLastTone && last <= utc.AddSeconds(1) && utc - last < TimeSpan.FromSeconds(1))
                        {
                            beaconLastTone = last; tone = true;
                        }
                    }
                    if (tone) beaconWindowEnd = default;
                    if (beacon.Observe(beaconLane, true, tone, utc) is DateTimeOffset end)
                    {
                        beaconWindowEnd = (beaconLastTone < end ? beaconLastTone : end).AddSeconds(15);
                        AddEvent("Identified CW end candidate; receive window until " + beaconWindowEnd.ToString("HH:mm:ss") + "Z");
                    }
                }
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException)
            { logger.LogDebug(error, "Ignored invalid ARICA-2 CW evidence"); }
        }
    }

    private async Task KissLoopAsync(CancellationToken token)
    {
        await foreach (var item in kissRequests.Reader.ReadAllAsync(token))
        {
            try { await SendAsync(item.Request, token, item.Job, item.Generation); }
            catch (Exception error) when (error is not OperationCanceledException)
            { lock (sync) AddEvent("KISS request rejected: " + error.Message); }
        }
    }

    private void AcceptKiss(byte[] data, DateTimeOffset observed)
    {
        lock (sync)
        {
            var now = DateTimeOffset.UtcNow;
            if (kissArm is not { } arm || observed < arm.Armed || observed > now.AddSeconds(1) || now >= arm.End) return;
            if (!Arica2Protocol.TryDecodeUplink(data, out var call, out var operation, out int group, out int slot, out var message) ||
                !string.Equals(call, config.Callsign.Trim(), StringComparison.OrdinalIgnoreCase) ||
                (operation == "image") != (config.Mission == "image")) return;
            kissArm = null; // One operator arm permits one application request.
            if (!kissRequests.Writer.TryWrite((new Arica2SendRequest
            {
                Operation = operation, GroupIndex = group, Slot = slot, Message = message,
                Principal = arm.Principal, ConfirmedWindowEndUtcMs = arm.End.ToUnixTimeMilliseconds()
            }, arm.Job, kissGeneration))) AddEvent("KISS request dropped: Station queue busy");
            else AddEvent("Local KISS request accepted: " + operation);
        }
    }

    private async Task ReceiveAsync(CancellationToken token)
    {
        await foreach (var frame in StationSignalService.ReadFramesAsync(StationSignalKind.StationSignalTelemetry, token))
        {
            try
            {
                using var document = JsonDocument.Parse(frame.Payload.ToByteArray());
                var root = document.RootElement;
                if (root.TryGetProperty("state", out var kind) && kind.GetString() == "arica2-kiss-request")
                {
                    if (root.TryGetProperty("hex", out var raw) && raw.GetString() is string kissHex &&
                        root.TryGetProperty("utc", out var time) && time.TryGetDateTimeOffset(out var observedKiss))
                        AcceptKiss(Convert.FromHexString(kissHex), observedKiss);
                    continue;
                }
                if (!root.TryGetProperty("state", out var state) || state.GetString() != "frame" ||
                    !root.TryGetProperty("crcValid", out var valid) || valid.ValueKind != JsonValueKind.True ||
                    !root.TryGetProperty("config", out var source) || !source.TryGetProperty("noradId", out var norad) ||
                    norad.GetInt32() != 68796 || (root.TryGetProperty("innerTransport", out var inner) && inner.ValueKind == JsonValueKind.True))
                    continue;
                if (!root.TryGetProperty("hex", out var hex) || hex.GetString() is not string text) continue;
                var data = Convert.FromHexString(text);
                var utc = root.TryGetProperty("utc", out var stamp) && stamp.TryGetDateTimeOffset(out var observed) ? observed : DateTimeOffset.UtcNow;
                lock (sync)
                {
                    // A valid downlink is evidence that the satellite has left its receive interval.
                    beaconWindowEnd = default;
                    var result = capture.Accept(data);
                    if (result is Arica2PacketResult.Added or Arica2PacketResult.Conflict) dirty = true;
                    if (result != Arica2PacketResult.NotImage)
                    {
                        if (Arica2Protocol.TryReadImagePacket(data, out int command, out int packet))
                        {
                            if (result != Arica2PacketResult.Duplicate) AddEvent($"RX 0x{command:X2} #{packet} {result}");
                            transaction?.ObserveImagePacket(packet, result == Arica2PacketResult.Added, utc);
                        }
                    }
                    else if (Arica2MessageDecoder.Decode(data) is { } message)
                    {
                        AddEvent($"RX {message.Destination}: {message.Text}");
                        transaction?.ObserveMessage(message, mailbox, utc);
                    }
                }
            }
            catch (Exception error) when (error is JsonException or FormatException or InvalidOperationException)
            { logger.LogDebug(error, "Ignored invalid ARICA-2 telemetry event"); }
        }
    }
}
