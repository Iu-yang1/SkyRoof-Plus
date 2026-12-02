using System.Text.Json;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal static class RemoteDecoderPresentation
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    internal static string Format(StationSignalKind kind, string json)
    {
        try
        {
            return kind switch
            {
                StationSignalKind.StationSignalCw => FormatCw(JsonSerializer.Deserialize<CwSnapshot>(json, JsonOptions)),
                StationSignalKind.StationSignalTelemetry => FormatTelemetry(JsonSerializer.Deserialize<TelemetrySnapshot>(json, JsonOptions)),
                _ => json
            };
        }
        catch (JsonException) { return json; }
    }

    private sealed record CwTrack(long Id, long AssociationHintId, double FrequencyHz, double SnrDb, string? Keying, bool Active);
    private sealed record CwText(long TrackId, long AssociationHintId, string? CommittedText, string? ProvisionalText);
    private sealed record CwSnapshot(string? Mode, string? State, long CompletedInferenceWindows, long SkippedInferenceWindows,
        string? LastError, CwTrack[]? Tracks, CwText[]? Transcripts);

    private static string FormatCw(CwSnapshot? snapshot)
    {
        if (snapshot is null) return "CW · No snapshot";
        var lines = new List<string>
        {
            $"CW · {snapshot.Mode} · {snapshot.State} · decoded {snapshot.CompletedInferenceWindows} · skipped {snapshot.SkippedInferenceWindows}"
        };
        if (!string.IsNullOrEmpty(snapshot.LastError)) lines.Add(snapshot.LastError);
        foreach (var track in snapshot.Tracks ?? [])
        {
            var transcript = snapshot.Transcripts?.FirstOrDefault(t => track.AssociationHintId != 0
                ? t.AssociationHintId == track.AssociationHintId : t.TrackId == track.Id);
            lines.Add($"{track.FrequencyHz:F1} Hz · {track.SnrDb:F1} dB · {track.Keying}{(track.Active ? " · RX" : "")}");
            lines.Add(transcript?.CommittedText ?? "");
            if (!string.IsNullOrEmpty(transcript?.ProvisionalText))
                lines.Add("Provisional: " + transcript.ProvisionalText);
        }
        return string.Join(Environment.NewLine, lines);
    }

    private sealed record TelemetryField(string? Name, string? Value);
    private sealed record TelemetryConfig(string? Satellite, int NoradId, string? Transmitter);
    private sealed record TelemetrySnapshot(string? State, string? Utc, TelemetryConfig? Config, bool? CrcValid,
        double? SnrDb, double? CfoHz, int? Length, string? Hex, string? Framing, string? Note, string? Error,
        string? Id, string? Format, string? Label, int? Received, int? Expected, bool? Complete, bool? Final,
        TelemetryField[]? Fields);

    private static string FormatTelemetry(TelemetrySnapshot? snapshot)
    {
        if (snapshot is null) return "Telemetry · No snapshot";
        var lines = new List<string>
        {
            $"{snapshot.Utc} · {snapshot.Config?.Satellite} · {snapshot.Config?.NoradId} · {snapshot.State}"
        };
        if (snapshot.State == "frame")
        {
            string crc = snapshot.CrcValid switch { true => "OK", false => "FAIL", _ => "UNVERIFIED" };
            lines.Add($"{snapshot.Framing} · {snapshot.Length} B · CRC/FEC {crc} · SNR {snapshot.SnrDb:F1} dB · CFO {snapshot.CfoHz:F1} Hz");
            foreach (var field in snapshot.Fields ?? []) lines.Add($"{field.Name}: {field.Value}");
            if (!string.IsNullOrEmpty(snapshot.Hex)) lines.Add("HEX: " + snapshot.Hex);
        }
        if (snapshot.State == "media")
            lines.Add($"{snapshot.Label} · {snapshot.Format} · {snapshot.Received}/{snapshot.Expected} · {(snapshot.Complete == true ? "complete" : "partial")} · ID {snapshot.Id}");
        if (!string.IsNullOrEmpty(snapshot.Note)) lines.Add(snapshot.Note);
        if (!string.IsNullOrEmpty(snapshot.Error)) lines.Add(snapshot.Error);
        return string.Join(Environment.NewLine, lines);
    }
}
