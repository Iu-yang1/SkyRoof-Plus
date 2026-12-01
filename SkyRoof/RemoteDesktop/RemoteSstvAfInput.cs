using System.Buffers.Binary;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed class RemoteSstvAfInput
{
    private ulong epoch;
    private ulong nextSample;
    private int channels;
    private bool initialized;

    internal (bool Reset, float[] Audio) Decode(StationSignalFrame frame)
    {
        if (frame.SampleRate != 48000 || frame.Channels is < 1 or > 2 ||
            frame.SampleCount <= 0 || frame.Payload.Length != (long)frame.SampleCount * frame.Channels * 2)
            throw new InvalidDataException("Invalid station SSTV PCM geometry.");
        bool reset = !initialized || epoch != frame.Epoch ||
            nextSample != frame.FirstSampleIndex || channels != frame.Channels;
        epoch = frame.Epoch;
        channels = frame.Channels;
        nextSample = frame.FirstSampleIndex + (ulong)frame.SampleCount;
        initialized = true;
        var input = frame.Payload.Span;
        var output = new float[frame.SampleCount];
        for (int i = 0; i < output.Length; i++)
        {
            int offset = i * channels * 2;
            int sample = BinaryPrimitives.ReadInt16LittleEndian(input[offset..]);
            if (channels == 2)
                sample += BinaryPrimitives.ReadInt16LittleEndian(input[(offset + 2)..]);
            output[i] = sample / (32768f * channels);
        }
        return (reset, output);
    }
}
