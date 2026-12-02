using static SkyRoof.Remote.Dsp.MfskQ65Abi;

namespace SkyRoof.Remote.Dsp;

internal sealed unsafe class NativeDigitalSlotDecoder : IDisposable
{
    private readonly NativeDigitalGeometry geometry;
    private nint handle;

    internal NativeDigitalSlotDecoder(NativeDigitalGeometry geometry)
    {
        this.geometry = geometry;
        var parameters = new Params { Size = (uint)sizeof(Params) };
        Q65Codec.Check(mfsk_params_init(geometry.Mode, ref parameters));
        handle = mfsk_decoder_open(geometry.Mode, ref parameters, 0, out int status);
        Q65Codec.Check(status);
        if (handle == 0) throw new InvalidDataException("Native slot decoder returned no handle.");
    }

    internal Q65Decode[] Decode(short[] samples, long period, bool usePrefixApi = false)
    {
        bool checkpoint = usePrefixApi && geometry.Mode == 0 && samples.Length == 141696 * 4;
        if (!checkpoint && samples.Length != geometry.Seconds * 48000) throw new ArgumentException("Complete UTC slot required.");
        var rows = new Row[64];
        int status = Read(samples, period, usePrefixApi, rows, out nuint count);
        if (count > (nuint)rows.Length)
        {
            rows = new Row[checked((int)count)];
            status = Read(samples, period, usePrefixApi, rows, out count);
        }
        Q65Codec.Check(status, handle);
        var result = new Q65Decode[(int)count];
        fixed (Row* output = rows)
            for (int i = 0; i < result.Length; i++)
            {
                var row = output + i;
                result[i] = new(NativeDigitalCodec.Text(row->Text), row->Frequency, row->Dt, row->Snr, row->Flags, row->IapType);
            }
        return result;
    }

    private int Read(short[] samples, long period, bool usePrefixApi, Row[] rows, out nuint count)
    {
        foreach (ref Row row in rows.AsSpan()) row.Size = (uint)sizeof(Row);
        fixed (short* audio = samples)
        fixed (Row* output = rows)
            return usePrefixApi
                ? mfsk_decoder_decode_prefix_i16(handle, audio, (nuint)samples.Length, 48000, period, output, (nuint)rows.Length, out count)
                : mfsk_decoder_decode_i16(handle, audio, (nuint)samples.Length, 48000, period, output, (nuint)rows.Length, out count);
    }

    public void Dispose()
    {
        if (handle == 0) return;
        mfsk_decoder_close(handle);
        handle = 0;
    }
}
