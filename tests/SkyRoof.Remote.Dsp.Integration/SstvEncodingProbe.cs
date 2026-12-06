using System.Drawing;
using System.Drawing.Imaging;
using System.IO.Pipes;
using System.Security.Principal;
using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;
using SkyRoof.Remote.Ipc;
using SkyRoof.SSTV;

internal static class SstvEncodingProbe
{
    internal static async Task RunAsync(string pipe)
    {
        using var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (_, ct) =>
            {
                var stream = new NamedPipeClientStream(".", pipe, PipeDirection.InOut,
                    PipeOptions.Asynchronous, TokenImpersonationLevel.None);
                try { await stream.ConnectAsync(5000, ct); return stream; }
                catch { await stream.DisposeAsync(); throw; }
            }
        };
        using var channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
            { HttpHandler = handler, MaxReceiveMessageSize = StationRpcLimits.MessageBytes });
        var dsp = new DspWaveform.DspWaveformClient(channel);
        var modes = await dsp.ListSstvModesAsync(new SstvModeQuery(), deadline: DateTime.UtcNow.AddSeconds(10));
        if (modes.Modes.Count != SstvTxModeProfile.All.Count || modes.Modes.Count < 40)
            throw new InvalidDataException("Remote SSTV catalogue differs from shared desktop catalogue.");
        var mode = SstvTxModeProfile.All.First(m => m.Name == "Robot BW 8");
        using var bitmap = new Bitmap(mode.Width, mode.Height);
        using (var g = Graphics.FromImage(bitmap)) g.Clear(Color.CornflowerBlue);
        using var png = new MemoryStream();
        bitmap.Save(png, ImageFormat.Png);
        var request = new SstvEncodeRequest { Mode = mode.Name, Png = ByteString.CopyFrom(png.ToArray()),
            Callsign = "K1ABC", IncludeCw = true, IncludeFsk = true };
        var reply = await dsp.EncodeSstvAsync(request, deadline: DateTime.UtcNow.AddSeconds(30));
        string expected = Path.Combine(Path.GetTempPath(), "skyroof-sstv-expected-" + Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            SstvRgbWaveExporter.Export(bitmap, mode, expected, stationId: new SstvIdOptions("K1ABC", true, true));
            if (!reply.Wav.Span.SequenceEqual(File.ReadAllBytes(expected)))
                throw new InvalidDataException("Remote SSTV output differs from desktop encoder.");
        }
        finally { if (File.Exists(expected)) File.Delete(expected); }
        var replay = await dsp.ReplaySstvAsync(new SstvReplayRequest { Wav = reply.Wav, Mode = mode.Name,
            AutoAfc = true }, deadline: DateTime.UtcNow.AddSeconds(60));
        using (var decoded = Image.FromStream(new MemoryStream(replay.Png.ToByteArray())))
        {
            if (replay.Mode != mode.Name || decoded.Width != mode.Width || decoded.Height != mode.Height)
                throw new InvalidDataException("Remote SSTV replay mode/dimensions differ.");
        }
        request.Mode = "invalid";
        try { await dsp.EncodeSstvAsync(request); throw new InvalidOperationException("Invalid mode accepted."); }
        catch (RpcException error) when (error.StatusCode == StatusCode.InvalidArgument) { }
        Console.WriteLine($"PASS: {modes.Modes.Count} shared SSTV modes; named-pipe waveform matches desktop bytes including CW/FSK ID.");
    }
}
