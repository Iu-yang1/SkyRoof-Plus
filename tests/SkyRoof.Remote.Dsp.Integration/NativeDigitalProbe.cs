using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using Google.Protobuf;
using Grpc.Net.Client;
using SkyRoof.Remote.Ipc;
using SkyRoof.Remote.SignalBus;

internal static class NativeDigitalProbe
{
    internal static async Task RunAsync(NamedSignalRing input, string outputName, string pipe)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var token = timeout.Token;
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
            { HttpHandler = handler, MaxReceiveMessageSize = 32 * 1024 * 1024, MaxSendMessageSize = 32 * 1024 * 1024 });
        var dsp = new DspWaveform.DspWaveformClient(channel);
        using var output = new NamedSignalRing(outputName, 64, 32768);
        ulong epoch = 500;
        foreach (var (mode, message) in new[] { ("FT8", "CQ K1ABC FN42"), ("MSK144", "K1ABC W9XYZ +00"), ("WSPR", "K1ABC FN42 37") })
        {
            var encoded = await dsp.EncodeNativeDigitalAsync(new NativeDigitalEncodeRequest
            { Mode = mode, Message = message, AudioHz = 1500, Gain = 0.5f }, cancellationToken: token);
            byte[] slot = new byte[encoded.SlotSeconds * 96000];
            encoded.Waveform.Pcm16.Span.CopyTo(slot.AsSpan(encoded.TxStartSamples12K * 8));
            var offline = await dsp.DecodeOfflineAfAsync(new OfflineAfDecodeRequest
                { Mode = mode, SampleRate = 48000, Pcm16 = ByteString.CopyFrom(slot) }, cancellationToken: token);
            if (!offline.Rows.Any(x => x.Text.Trim() == message))
                throw new InvalidDataException("Native offline IPC failed: " + mode);
            await dsp.ConfigureNativeDigitalAsync(new NativeDigitalRxConfiguration
                { Enabled = true, Mode = mode, RxHz = 1500, ToleranceHz = 100 }, cancellationToken: token);
            input.ResetEpoch(++epoch);
            await FeedAsync(input, slot, encoded.SlotSeconds, token);
            if (mode == "FT8") await AssertAsync(output, mode, message, epoch, token, "early");
            await AssertAsync(output, mode, message, epoch, token, mode == "MSK144" ? "ping" : "final");
            Console.WriteLine("PASS: native " + mode + " encode/offline/live DSP IPC and SignalBus.");
        }
        await dsp.ConfigureNativeDigitalAsync(new NativeDigitalRxConfiguration { Enabled = false }, cancellationToken: token);
    }

    private static async Task FeedAsync(NamedSignalRing input, byte[] slot, int seconds, CancellationToken token)
    {
        byte[] timeline = new byte[slot.Length + 192000];
        slot.CopyTo(timeline, 96000);
        long now = DateTime.UtcNow.Ticks, interval = seconds * TimeSpan.TicksPerSecond;
        long start = (now - DateTime.UnixEpoch.Ticks) / interval * interval + DateTime.UnixEpoch.Ticks - TimeSpan.TicksPerSecond;
        long stamp = Stopwatch.GetTimestamp();
        for (int index = 0; index < timeline.Length / 2; index += 960)
        {
            long ticks = stamp + (long)(((start - now) / (double)TimeSpan.TicksPerSecond +
                (index + 960) / 48000.0) * Stopwatch.Frequency);
            input.Publish((ulong)index, ticks, 48000, 960, timeline.AsSpan(index * 2, 1920).ToArray());
            if (index / 960 % 4 == 3) await Task.Delay(20, token);
        }
    }

    private static async Task AssertAsync(NamedSignalRing output, string mode, string message, ulong epoch, CancellationToken token, string stage)
    {
        var cursor = new SignalCursor();
        while (true)
        {
            while (output.TryReadNext(cursor, out var frame) && frame is not null)
            {
                using var json = JsonDocument.Parse(frame.Payload);
                var row = json.RootElement;
                if (row.GetProperty("state").GetString() == "error")
                    throw new InvalidDataException(row.GetProperty("error").GetString());
                if (row.TryGetProperty("sourceEpoch", out var source) && source.GetUInt64() == epoch &&
                    row.GetProperty("mode").GetString() == mode && row.GetProperty("stage").GetString() == stage &&
                    row.GetProperty("messages").EnumerateArray().Any(x => x.GetProperty("text").GetString()?.Trim() == message)) return;
            }
            await Task.Delay(50, token);
        }
    }
}
