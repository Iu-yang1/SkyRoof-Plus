using VE3NEA.SkyTlm.Audio;
using VE3NEA.SkyTlm.Core;
using VE3NEA.SkyTlm.Imaging;

namespace SkyRoof.Remote.Dsp;

internal sealed record TelemetryMediaProduct(string Extension, byte[] Bytes, string Label,
    int Received, int Expected, bool Complete, string? StreamKey = null, bool Final = true, double? StartSeconds = null);

internal sealed class TelemetryMediaAssembler : IDisposable
{
    private readonly IImageAssembler? _image;
    private IAudioAssembler? _voice;
    private readonly bool _unne;
    private readonly UnneReplayVoiceAssembler? _unneVoice;

    internal TelemetryMediaAssembler(SignalParams signal, int norad, Action<TelemetryMediaProduct> publish, bool unne = false, bool offlineReplay = false)
    {
        _unne = unne && signal.Framing == Framing.HADES;
        // UNNE Type 15 uses the same CODEC2 700C payload, but not the HADES-SA image protocol.
        if (signal.Framing == Framing.HADES && norad != 68446 && !_unne) return;
        _image = _unne ? null : ImageAssemblerFactory.Create(signal, norad);
        if (_image is not null)
        {
            _image.ImageCompleted += product => PublishImage(product, true, publish);
            _image.ImageUpdated += product => PublishImage(product, false, publish);
        }
        if (_unne && offlineReplay)
        {
            _unneVoice = new(publish);
            return;
        }
        try
        {
            _voice = AudioAssemblerFactory.Create(signal, norad);
            if (_voice is not null)
                _voice.VoiceCompleted += product => publish(new("wav", product.Wav,
                    $"{(_unne ? "UNNE-1B CODEC2 700C" : "Codec2")} · {product.DurationSeconds:F1}s (received span, no per-fragment CRC)",
                    product.SubFramesReceived, product.SubFramesExpected, product.Complete));
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or
            BadImageFormatException or InvalidOperationException)
        {
            Serilog.Log.Warning("Telemetry voice assembler unavailable ({Type})", error.GetType().Name);
        }
    }

    private static void PublishImage(ImageProduct product, bool final, Action<TelemetryMediaProduct> publish)
    {
        string key = $"image:{product.Source}:{product.ImageId}";
        if (product.Jpeg.Length > 0)
            publish(new("jpg", product.Jpeg, $"Image {product.ImageId} · {product.Width}×{product.Height}",
                product.FragmentsReceived, product.FragmentsExpected, product.Complete, key, final));
        else if (product.Text is { } text && final)
            publish(new("txt", System.Text.Encoding.UTF8.GetBytes(text), $"Text {product.ImageId}",
                product.FragmentsReceived, product.FragmentsExpected, product.Complete, key, true));
    }

    internal void Push(Frame frame)
    {
        _image?.Push(frame);
        if (_unneVoice is not null) { _unneVoice.Push(frame); return; }
        if (_unne)
        {
            // N6RFM/HADESx-Decoder docs/voice.md at 2383869 confirms the same 35-byte
            // mask and ten 28-bit frames. Adapt only the private assembler input header.
            // Never change the archived frame or claim CRC validity.
            if (frame.Framing != Framing.HADES || frame.Bytes.Length != 37 ||
                frame.Bytes[0] != 0xFC || frame.CrcValid is not null) return;
            byte[] adapted = (byte[])frame.Bytes.Clone();
            adapted[0] = 0xB3;
            _voice?.Push(frame with { Bytes = adapted });
        }
        else _voice?.Push(frame);
    }

    internal void Flush()
    {
        _image?.Flush();
        _voice?.Flush();
        _unneVoice?.Flush();
    }

    public void Dispose()
    {
        Flush();
        (_voice as IDisposable)?.Dispose();
        _voice = null;
    }
}
