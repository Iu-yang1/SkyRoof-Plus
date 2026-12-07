using System.Drawing;
using System.Drawing.Imaging;
using Google.Protobuf;
using Grpc.Core;
using SkyRoof.Remote.Ipc;
using SkyRoof.SSTV;

namespace SkyRoof.Remote.Dsp;

public sealed partial class DspWaveformService
{
    public override Task<SstvModeList> ListSstvModes(SstvModeQuery request, ServerCallContext context)
    {
        var result = new SstvModeList();
        result.Modes.AddRange(SstvTxModeProfile.All.Select(mode =>
        {
            var timing = SstvRasterTiming.For(mode);
            return new SstvModeInfo { Name = mode.Name, Width = mode.Width, Height = mode.Height,
                HeaderMs = SstvRasterTiming.HeaderMs(mode), LineMs = timing.LineMs, Lines = timing.Lines };
        }));
        return Task.FromResult(result);
    }

    public override async Task<SstvEncodedWav> EncodeSstv(SstvEncodeRequest request, ServerCallContext context)
    {
        var mode = SstvTxModeProfile.All.FirstOrDefault(m => m.Name == request.Mode) ??
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Unknown SSTV mode."));
        if (request.Png.Length == 0 || request.Png.Length > 4 * 1024 * 1024)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Expected mode-sized PNG (up to 4 MiB)."));
        try
        {
            return await Task.Run(() => EncodeImage(request, mode, context.CancellationToken), context.CancellationToken);
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException)
        { throw new RpcException(new Status(StatusCode.InvalidArgument, error.Message)); }
    }

    private static SstvEncodedWav EncodeImage(SstvEncodeRequest request, SstvTxModeProfile mode, CancellationToken token)
    {
        using var stream = new MemoryStream(request.Png.ToByteArray(), writable: false);
        using var image = Image.FromStream(stream, false, true);
        if (image.RawFormat.Guid != ImageFormat.Png.Guid || image.Width != mode.Width || image.Height != mode.Height)
            throw new InvalidDataException("PNG dimensions must match the selected SSTV mode.");
        using var bitmap = new Bitmap(image);
        string path = Path.Combine(Path.GetTempPath(), "skyroof-sstv-" + Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            var id = new SstvIdOptions(request.Callsign, request.IncludeCw, request.IncludeFsk);
            SstvRgbWaveExporter.Export(bitmap, mode, path, token, id,
                new SstvTxWaveOptions(request.ClockPpm, request.HasLevel ? request.Level : null));
            token.ThrowIfCancellationRequested();
            return new SstvEncodedWav { Wav = ByteString.CopyFrom(File.ReadAllBytes(path)) };
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
}
