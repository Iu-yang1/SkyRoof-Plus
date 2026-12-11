namespace SkyRoof.Remote.Foundation.IcomLan;

public enum IcomLanModulationInput : byte
{
    Mic = 0, Acc = 1, MicAcc = 2, Usb = 3, MicUsb = 4, Lan = 5
}

// Explicit register control. A receive-only login must not silently change
// the radio's front-panel microphone source.
public sealed class IcomLanModulationControl(IcomLanCivSocket socket, byte radioAddress, bool wlan = false)
{
    private readonly IcomLanCivControl _control = new(socket, radioAddress);

    private byte Register(bool data) => (byte)((data ? 0x16 : 0x15) + (wlan ? 3 : 0));

    public async Task<IcomLanModulationInput> ReadAsync(bool dataMode, CancellationToken ct)
    {
        byte[] value = await socket.QueryAsync(new(radioAddress, 0xE0,
            [0x1A, 5, 1, Register(dataMode)], 1), ct);
        if (wlan) return value[0] switch { 0 => IcomLanModulationInput.Mic, 1 => IcomLanModulationInput.Usb, 2 => IcomLanModulationInput.MicUsb, 3 => IcomLanModulationInput.Lan, _ => throw new InvalidDataException("Invalid WLAN MOD input.") };
        if (value[0] > 5) throw new InvalidDataException("Invalid IC-9700 MOD input.");
        return (IcomLanModulationInput)value[0];
    }

    public async Task SetAsync(bool dataMode, IcomLanModulationInput input, CancellationToken ct)
    {
        if (!Enum.IsDefined(input)) throw new ArgumentOutOfRangeException(nameof(input));
        byte wire = wlan ? (byte)(input switch { IcomLanModulationInput.Mic => 0, IcomLanModulationInput.Usb => 1, IcomLanModulationInput.MicUsb => 2, IcomLanModulationInput.Lan => 3, _ => throw new ArgumentException("IC-705 has no ACC MOD input.") }) : (byte)input;
        await _control.WriteAsync([0x1A, 5, 1, Register(dataMode), wire], ct);
        if (await ReadAsync(dataMode, ct) != input)
            throw new IOException("Icom MOD input readback differs.");
    }
}
