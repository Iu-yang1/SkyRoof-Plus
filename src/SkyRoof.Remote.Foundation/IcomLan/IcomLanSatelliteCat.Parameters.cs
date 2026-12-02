namespace SkyRoof.Remote.Foundation.IcomLan;

public sealed partial class IcomLanSatelliteCat
{
    public async Task<string> ParameterAsync(string name, bool sub, string? value, int range, int edge,
        CancellationToken ct)
    {
        var parameter = IcomRadioParameter.Resolve(name, sub, range, edge);
        byte[]? expected = value is null ? null : parameter.Encode(value);
        await _bandGate.WaitAsync(ct);
        try
        {
            if (name == "RF_GAIN") await _control.SelectBandAsync(sub, ct);
            try
            {
                if (expected is not null) await _control.WriteAsync([.. parameter.Query, .. expected], ct);
                byte[] actual = await CivSocket.QueryAsync(new(RadioAddress, 0xE0, parameter.Query, parameter.Length), ct);
                string readback = parameter.Decode(actual);
                if (expected is not null && !expected.AsSpan().SequenceEqual(parameter.Encode(readback)))
                    throw new IOException("Radio parameter readback differs from request.");
                return readback;
            }
            finally
            {
                if (name == "RF_GAIN" && sub && !CivSocket.QueryFailureTask.IsCompleted)
                    await _control.SelectBandAsync(false, ct);
            }
        }
        finally { _bandGate.Release(); }
    }
}
