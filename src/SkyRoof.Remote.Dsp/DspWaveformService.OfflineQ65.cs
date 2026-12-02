using System.Buffers.Binary;
using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Dsp;

public sealed partial class DspWaveformService
{
    public override async Task DecodeOfflineQ65(IAsyncStreamReader<OfflineQ65Slot> input,
        IServerStreamWriter<OfflineQ65SlotResult> output, ServerCallContext context)
    {
        var token = context.CancellationToken;
        Q65Decoder? decoder = null;
        Q65RxConfiguration? profile = null;
        long previous = -1;
        try
        {
            while (await input.MoveNext(token))
            {
                var slot = input.Current;
                var config = slot.Config ?? throw new ArgumentException("Q65 receive profile required.");
                var geometry = Q65Codec.Geometry(config.Submode);
                if (slot.PeriodIndex < 0 || slot.PeriodIndex <= previous ||
                    slot.Pcm16.Length != geometry.Seconds * 96000)
                    throw new ArgumentException("Q65 requires complete ordered 48 kHz PCM slots.");
                if (profile is not null && !profile.Equals(config))
                    throw new ArgumentException("Q65 profile changed within an offline series.");
                if (decoder is null || slot.PeriodIndex - previous > 2)
                {
                    decoder?.Dispose();
                    decoder = new Q65Decoder(geometry, config);
                    profile = config.Clone();
                }
                previous = slot.PeriodIndex;
                var samples = new short[slot.Pcm16.Length / 2];
                for (int i = 0; i < samples.Length; i++)
                    samples[i] = BinaryPrimitives.ReadInt16LittleEndian(slot.Pcm16.Span[(i * 2)..]);
                var result = new OfflineQ65SlotResult { PeriodIndex = previous };
                foreach (var row in decoder.Decode(samples, previous, 48000))
                    result.Rows.Add(new OfflineAfDecodeRow { Text = row.Text, FrequencyHz = row.FrequencyHz,
                        DtSeconds = row.DtSeconds, SnrDb = row.SnrDb, Flags = row.Flags, ApType = row.ApType });
                await output.WriteAsync(result, token);
            }
        }
        catch (ArgumentException error) { throw new RpcException(new Status(StatusCode.InvalidArgument, error.Message)); }
        catch (Exception error) when (error is InvalidDataException or DllNotFoundException or EntryPointNotFoundException)
        { throw new RpcException(new Status(StatusCode.Unavailable, error.Message)); }
        finally { decoder?.Dispose(); }
    }
}
