using System.Drawing.Imaging;
using Google.Protobuf;
using Grpc.Core;
using SkyRoof.Remote.Ipc;
using SkyRoof.SSTV;

namespace SkyRoof.Remote.Dsp;

public sealed partial class DspWaveformService
{
    public override async Task<SstvReplayResult> ReplaySstv(SstvReplayRequest request, ServerCallContext context)
    {
        if (request.Wav.Length < 44 || request.Wav.Length > 540 * 48000 * 2 + 65536 ||
            request.AfShiftHz is < -500 or > 500 || !double.IsFinite(request.ClockPpm) ||
            Math.Abs(request.ClockPpm) > 1000 || !double.IsFinite(request.PhaseMs) || Math.Abs(request.PhaseMs) > 2000)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid SSTV WAV or calibration."));
        try { return await Task.Run(() => DecodeSstvReplay(request, context.CancellationToken), context.CancellationToken); }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or EndOfStreamException or NotSupportedException)
        { throw new RpcException(new Status(StatusCode.InvalidArgument, error.Message)); }
    }

    private static SstvReplayResult DecodeSstvReplay(SstvReplayRequest request, CancellationToken token)
    {
        string path = Path.Combine(Path.GetTempPath(), "skyroof-sstv-rx-" + Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            using (var input = File.Create(path)) request.Wav.WriteTo(input);
            var identity = request.Headerless ? null : SstvVisModeIdentifier.DetectWave(path, request.AfShiftHz, token);
            var mode = request.Mode.Length == 0 ? identity?.Profile : SstvTxModeProfile.All.FirstOrDefault(m => m.Name == request.Mode);
            if (mode == null) throw new ArgumentException("Choose a manual SSTV mode when VIS is unavailable.");
            double offset = request.AutoAfc && identity.HasValue ? identity.Value.FrequencyOffsetHz - request.AfShiftHz : -request.AfShiftHz;
            token.ThrowIfCancellationRequested();
            using var image = SstvOfflineRasterDecoder.Decode(path, mode, identity?.LeadingAudio ?? default,
                offset, request.ClockPpm, new SstvRasterReplayOptions(request.Headerless, request.PhaseMs, token,
                    new(request.FilterPreset, request.BlackOffsetHz, request.WhiteOffsetHz)));
            using var png = new MemoryStream();
            image.Save(png, ImageFormat.Png);
            return new SstvReplayResult { Png = ByteString.CopyFrom(png.ToArray()), Mode = mode.Name };
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
}
