using SkyRoof.Remote.Foundation.IcomLan;
using SkyRoof.Remote.Foundation.Media;

namespace SkyRoof.Remote.Device;

// A sealed waveform does not use the microphone jitter buffer: dropping or
// reordering any of its samples would corrupt the digital modulation.
internal sealed class TimedNativeWaveform
{
    private readonly IcomLanAudioSocket _socket;
    private readonly IcomLanAudioCodec _codec;
    private readonly int _rate;
    private readonly short[] _samples;
    private readonly short[] _frame;
    private int _offset, _remainder;
    private readonly int _sourceSamples;

    public TimedNativeWaveform(IcomLanAudioSocket socket, int rate,
        IcomLanAudioCodec codec, byte[] pcm)
    {
        _socket = socket;
        _rate = rate;
        _sourceSamples = pcm.Length / 2;
        _codec = codec;
        _frame = new short[(rate + 49) / 50];
        var resampler = new IcomLanAudioResampler(rate);
        int count = checked((int)Math.Round(pcm.Length / 2.0 * rate / 48000));
        // Complete the sinc tail using silence, retaining the requested duration.
        var padded = new byte[pcm.Length + 48];
        pcm.CopyTo(padded, 0);
        var converted = resampler.Process(padded, 48000);
        if (converted.Length < count) throw new InvalidDataException("Incomplete TX waveform conversion.");
        _samples = Array.ConvertAll(converted[..count], value =>
            (short)Math.Clamp(Math.Round(value * 32768.0), -32768, 32767));
    }

    public bool Completed => _offset >= _samples.Length;
    public long ProcessedSourceSamples => _samples.Length == 0 ? 0 :
        (long)Math.Round(_offset * (double)_sourceSamples / _samples.Length);

    public void SendNext(CancellationToken ct)
    {
        int count = _rate / 50;
        _remainder += _rate % 50;
        if (_remainder >= 50) { count++; _remainder -= 50; }
        int remaining = Math.Min(count, _samples.Length - _offset);
        _samples.AsSpan(_offset, remaining).CopyTo(_frame);
        _frame.AsSpan(remaining, count - remaining).Clear();
        _socket.SendPcm(_frame.AsSpan(0, count), _codec, ct);
        _offset += remaining;
    }
}
