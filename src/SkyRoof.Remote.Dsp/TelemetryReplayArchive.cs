using System.Text.Json;
using System.Text.Json.Nodes;
using SkyRoof.Remote.Foundation.Signals;
using SkyRoof.Remote.Ipc;
using SkyRoof.Telemetry;

namespace SkyRoof.Remote.Dsp;

/// <summary>One attempt's local durable output. Never use the live telemetry archive or signal bus.
/// Caller supplies a dedicated replay archive root, not a live telemetry directory.</summary>
internal sealed class TelemetryReplayArchive : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly ReplayIdentity _identity;
    private readonly TelemetryRxConfiguration _profile;
    private readonly StreamWriter _frames;
    private readonly StreamWriter _rawFrames;
    private long _frameIndex;
    private readonly StreamWriter _products;
    private StreamWriter? _spectrum;
    private readonly Arica2CaptureSession? _arica;
    private readonly StreamWriter? _aricaEvidence;
    private bool _complete;
    private readonly Dictionary<string, List<double>> _verifiedPositions = new(StringComparer.Ordinal);
    public string DirectoryPath { get; }

    public TelemetryReplayArchive(string root, ReplayIdentity identity, TelemetryRxConfiguration profile,
        ReplayDecodeOptions options, int sampleRate, ReplayRecordingMetadata? metadata = null)
    {
        _identity = identity;
        _profile = profile.Clone();
        if (identity.SessionId == Guid.Empty || identity.RecordingId == Guid.Empty ||
            identity.AttemptId == Guid.Empty || identity.NoradId != profile.NoradId || sampleRate <= 0)
            throw new ArgumentException("Invalid replay archive identity.");
        DirectoryPath = Path.Combine(root, "OfflineReplay", identity.SessionId.ToString("N"),
            identity.RecordingId.ToString("N"), identity.AttemptId.ToString("N"));
        Directory.CreateDirectory(DirectoryPath);
        _frames = OpenNew("frames.jsonl");
        try
        {
            _products = OpenNew("products.jsonl");
            try
            {
                File.WriteAllText(Path.Combine(DirectoryPath, "attempt.json"), JsonSerializer.Serialize(new
                {
                    identity, options, sampleRate, metadata,
                    utcSource = identity.RecordingStartUtc.HasValue ?
                        (metadata?.StartUtc == identity.RecordingStartUtc ? metadata?.TimeSource : "Operator supplied UTC") : null,
                    profile = Google.Protobuf.JsonFormatter.Default.Format(_profile)
                }, Json));
            }
            catch { _products.Dispose(); throw; }
        }
        catch { _frames.Dispose(); throw; }
        if (identity.NoradId == 68796)
        {
            try
            {
                var evidence = OpenNew("arica2-evidence.log");
                _aricaEvidence = evidence;
                _arica = new(bytes => evidence.WriteLine(string.Join(" ",
                    Arica2Protocol.EncodeKiss(bytes).Select(b => b.ToString("X2")))));
            }
            catch { _products.Dispose(); _frames.Dispose(); throw; }
        }
        try { _rawFrames = OpenNew("raw-frames.jsonl"); }
        catch
        {
            _aricaEvidence?.Dispose();
            _products.Dispose();
            _frames.Dispose();
            throw;
        }
    }

    private StreamWriter OpenNew(string name) => new(new FileStream(Path.Combine(DirectoryPath, name),
        FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { AutoFlush = true };

    // Quantize to one dB for the display only. Original IQ and decoded results remain intact.
    public void AcceptSpectrum(ReplaySpectrumRow row)
    {
        _spectrum ??= OpenNew("spectrum.jsonl");
        byte[] bins = Array.ConvertAll(row.Dbfs, value => (byte)Math.Clamp((int)Math.Round(value + 180), 0, 255));
        _spectrum.WriteLine(JsonSerializer.Serialize(new
        {
            row.FirstSample, row.EndSample, bins
        }, Json));
    }

    public void AcceptFrame(ReplayFrame result)
    {
        if (result.Identity != _identity || _complete) throw new InvalidOperationException("Replay archive identity mismatch or already complete.");
        var frame = result.Frame;
        var raw = CreateFrameRecord(result);
        // Persist link-layer evidence before any business parser or media handler.
        _rawFrames.WriteLine(raw.ToJsonString(Json));
        _frameIndex++;
        if (frame.CrcValid == true && result.RecordingSeconds is double at) RememberVerified(result, at);
        var parsed = TelemetryFrameFields.Read(_profile, frame, result.InnerTransport);
        Arica2MessageResponse? message = null;
        Arica2PacketResult? packet = null;
        string? mediaError = null;
        if (_arica is not null && frame.CrcValid == true && !result.InnerTransport)
        {
            try
            {
                packet = _arica.Accept(frame.Bytes);
                if (packet == Arica2PacketResult.NotImage) message = Arica2MessageDecoder.Decode(frame.Bytes);
            }
            catch (Exception error) when (error is ArgumentException or InvalidDataException or IndexOutOfRangeException or FormatException or OverflowException)
            {
                Serilog.Log.Warning(error, "ARICA replay payload interpretation failed at frame {FrameIndex}", _frameIndex - 1);
                mediaError = error.Message;
            }
        }
        raw["payloadStatus"] = parsed.Status;
        raw["parserId"] = parsed.ParserId;
        raw["parserVersion"] = parsed.ParserVersion;
        raw["protocolVersion"] = parsed.ProtocolVersion;
        raw["packetLayout"] = parsed.PacketLayout;
        raw["packetType"] = JsonSerializer.SerializeToNode(parsed.PacketType, Json);
        raw["fields"] = JsonSerializer.SerializeToNode(parsed.Fields, Json);
        raw["mediaError"] = mediaError;
        raw["aricaPacket"] = packet?.ToString();
        raw["aricaMessage"] = JsonSerializer.SerializeToNode(message, Json);
        _frames.WriteLine(raw.ToJsonString(Json));
    }

    private JsonObject CreateFrameRecord(ReplayFrame result)
    {
        var frame = result.Frame;
        DateTimeOffset? capturedUtc = result.RecordingSeconds is double seconds &&
            _identity.RecordingStartUtc is DateTimeOffset start ? start.AddSeconds(seconds) : null;
        return JsonSerializer.SerializeToNode(new
        {
            sourceKind = _identity.SourceKind, _identity.SessionId, _identity.RecordingId, _identity.AttemptId,
            _identity.NoradId, satellite = _profile.Satellite, transmitter = _profile.Transmitter, frameIndex = _frameIndex, result.SamplesConsumed, result.RecordingSeconds, capturedUtc, result.DecodedUtc,
            timestampBasis = "decoder-relative estimate; not a verified RF frame start",
            result.InnerTransport, result.RecoverySource, hex = Convert.ToHexString(frame.Bytes), length = frame.Bytes.Length,
            byteRepresentation = "decoded-link-layer", frame.CrcValid, framing = frame.Framing.ToString(),
            cfoHz = double.IsFinite(frame.CfoHz) ? (double?)frame.CfoHz : null,
            snrDb = double.IsFinite(frame.SnrDb) ? (double?)frame.SnrDb : null,
            frame.CorrectedBits, frame.ErasedBytes, frame.Note
        }, Json) as JsonObject ?? throw new InvalidOperationException("Frame record must be a JSON object.");
    }

    private static string FrameKey(ReplayFrame frame) =>
        frame.InnerTransport + ":" + frame.Frame.Framing + ":" + Convert.ToHexString(frame.Frame.Bytes);

    private void RememberVerified(ReplayFrame frame, double at)
    {
        string key = FrameKey(frame);
        if (!_verifiedPositions.TryGetValue(key, out var times)) _verifiedPositions[key] = times = [];
        times.Add(at);
    }

    public void AcceptSupplemental(IEnumerable<ReplayFrame> frames)
    {
        foreach (var frame in frames.OrderBy(f => f.RecordingSeconds))
        {
            if (frame.Frame.CrcValid != true || frame.RecordingSeconds is not double at) continue;
            // Never deduplicate identical payloads at distinct RF times.
            if (_verifiedPositions.TryGetValue(FrameKey(frame), out var times) &&
                times.Any(t => Math.Abs(t - at) <= .25)) continue;
            AcceptFrame(frame);
        }
    }

    public void AcceptProduct(ReplayProduct result)
    {
        if (result.Identity != _identity || _complete) throw new InvalidOperationException("Replay archive identity mismatch or already complete.");
        var p = result.Product;
        if (!TelemetryProductStore.ValidFormat(p.Extension)) throw new InvalidDataException("Unknown media format.");
        // Persist only final native products; incomplete final products retain their completeness flag.
        if (!p.Final) return;
        string name = Guid.NewGuid().ToString("N") + "." + p.Extension;
        File.WriteAllBytes(Path.Combine(DirectoryPath, name), p.Bytes);
        _products.WriteLine(JsonSerializer.Serialize(new
        {
            identity = _identity, file = name, p.Label, p.Received, p.Expected, p.Complete,
            p.Final, p.StreamKey, bytes = p.Bytes.Length, result.SamplesConsumed, result.DecodedUtc,
            result.RecordingStartSeconds, result.MayIncludePreRoll,
            capturedStartUtc = result.RecordingStartSeconds is double startSeconds &&
                _identity.RecordingStartUtc is DateTimeOffset start ? (DateTimeOffset?)start.AddSeconds(startSeconds) : null
        }, Json));
    }

    public void Complete()
    {
        if (_complete) return;
        if (_arica is not null)
        {
            _aricaEvidence?.Flush();
            foreach (int command in _arica.CommandIds)
            {
                var image = _arica.Associated(command);
                if (image is null) continue;
                string? contiguous = null, partial = null;
                if (image.ContiguousJpeg is byte[] jpeg)
                {
                    contiguous = $"arica2-{command:X2}-contiguous.jpg";
                    File.WriteAllBytes(Path.Combine(DirectoryPath, contiguous), jpeg);
                }
                if (image.Partial is { } recovered)
                {
                    partial = $"arica2-{command:X2}-partial.jpg";
                    File.WriteAllBytes(Path.Combine(DirectoryPath, partial), recovered.Jpeg);
                }
                _products.WriteLine(JsonSerializer.Serialize(new
                {
                    identity = _identity, kind = "arica2-image-candidate", command,
                    image.Progress, image.SourceCommands, contiguous, partial,
                    recoveredIntervals = image.Partial?.RecoveredIntervals,
                    headerFromTemplate = image.Partial?.HeaderFromTemplate,
                    endObserved = image.Partial?.EndObserved,
                    allIntervalsObserved = image.Partial?.AllIntervalsObserved,
                    // Contiguous SOI/EOI is not an independent JPEG validation.
                    validatedJpeg = false, decodedUtc = DateTimeOffset.UtcNow
                }, Json));
            }
        }
        // Close the evidence and result streams before publishing completion.
        // Windows readers can then open the finalized archive with ordinary sharing.
        Dispose();
        File.WriteAllText(Path.Combine(DirectoryPath, "completed.json"),
            JsonSerializer.Serialize(new { completedUtc = DateTimeOffset.UtcNow }, Json));
        _complete = true;
    }

    public void Dispose()
    {
        _spectrum?.Dispose();
        _aricaEvidence?.Dispose();
        _rawFrames.Dispose();
        _frames.Dispose();
        _products.Dispose();
    }
}
