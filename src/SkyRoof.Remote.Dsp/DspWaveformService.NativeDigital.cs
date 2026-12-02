using System.Buffers.Binary;
using System.Security.Cryptography;
using Google.Protobuf;
using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Dsp;

public sealed partial class DspWaveformService
{
    public override Task<NativeDigitalRxConfiguration> ConfigureNativeDigital(NativeDigitalRxConfiguration request, ServerCallContext context)
    {
        try { return Task.FromResult(digital.Configure(request)); }
        catch (ArgumentException ex) { throw new RpcException(new Status(StatusCode.InvalidArgument, ex.Message)); }
        catch (Exception ex) when (ex is InvalidDataException or DllNotFoundException or EntryPointNotFoundException)
        { throw new RpcException(new Status(StatusCode.Unavailable, ex.Message)); }
    }

    public override async Task<NativeDigitalWaveform> EncodeNativeDigital(NativeDigitalEncodeRequest request, ServerCallContext context)
    {
        try
        {
            return await Task.Run(() => EncodeDigital(request), context.CancellationToken);
        }
        catch (ArgumentException ex) { throw new RpcException(new Status(StatusCode.InvalidArgument, ex.Message)); }
        catch (Exception ex) when (ex is InvalidDataException or DllNotFoundException or EntryPointNotFoundException)
        { throw new RpcException(new Status(StatusCode.Unavailable, ex.Message)); }
    }

    private static NativeDigitalWaveform EncodeDigital(NativeDigitalEncodeRequest request)
    {
        var geometry = NativeDigitalCodec.Geometry(request.Mode.ToUpperInvariant(), request.PeriodSeconds);
        var pcm = NativeDigitalCodec.Encode(geometry, request.Message, request.AudioHz, request.Gain);
        var bytes = new byte[pcm.Length * 2];
        int offset = 0;
        foreach (short value in pcm)
        {
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(offset, 2), value);
            offset += 2;
        }
        return new() { SlotSeconds = geometry.Seconds, TxStartSamples12K = geometry.Start12k,
            Waveform = new EncodedWaveform { SampleRate = 48000, Pcm16 = ByteString.CopyFrom(bytes),
                Sha256 = Convert.ToHexString(SHA256.HashData(bytes)) } };
    }

    private static void DecodeNativeDigital(OfflineAfDecodeRequest request, OfflineAfDecodeResult result)
    {
        var g = NativeDigitalCodec.Geometry(result.Mode);
        var pcm = new short[request.Pcm16.Length / 2];
        int at = 0;
        foreach (ref short value in pcm.AsSpan())
        {
            value = BinaryPrimitives.ReadInt16LittleEndian(request.Pcm16.Span[at..]);
            at += 2;
        }
        IEnumerable<Q65Decode> decoded;
        if (g.Mode == 20)
        {
            if (pcm.Length == 0) throw new ArgumentException("MSK144 requires audio samples.");
            using var receiver = new NativeMskReceiver(request.HasRxHz ? request.RxHz : 1500,
                request.HasToleranceHz ? request.ToleranceHz : 100);
            var rows = new List<Q65Decode>();
            for (int i = 0; i < pcm.Length; i += 14400)
                rows.AddRange(receiver.Push(pcm.AsSpan(i, Math.Min(14400, pcm.Length - i))));
            decoded = rows;
        }
        else
        {
            using var decoder = new NativeDigitalSlotDecoder(g);
            decoded = decoder.Decode(pcm, long.MinValue);
        }
        foreach (var row in decoded)
            result.Rows.Add(new OfflineAfDecodeRow { Text = row.Text, FrequencyHz = row.FrequencyHz,
                DtSeconds = row.DtSeconds, SnrDb = row.SnrDb, Flags = row.Flags, ApType = row.ApType });
    }
}
