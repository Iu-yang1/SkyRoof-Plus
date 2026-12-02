internal sealed partial class FakeNativeSatelliteState
{
    private readonly byte[][] _frequency = [[0, 0, 0x90, 0x45, 1], [0, 0, 0x65, 0x35, 4]];
    private readonly byte[][] _mode = [[1, 1], [0, 1]];
    private readonly byte[][] _data = [[0, 0], [0, 0]];
    private int _selected, _vfo;
    private int SelectedIndex => _satellite == 1 ? _selected : _vfo;
    private readonly byte[][] _tones = [[0, 0x08, 0x85], [0, 0x10, 0x00]];
    private readonly byte[] _toneEnabled = [0, 0];
    internal int ToneWrites { get; private set; }
    internal bool TxTone670 => _tones[1].AsSpan().SequenceEqual(new byte[] { 0, 0x06, 0x70 }) && _toneEnabled[1] == 1;
    internal bool RxToneUnchanged => _tones[0].AsSpan().SequenceEqual(new byte[] { 0, 0x08, 0x85 }) && _toneEnabled[0] == 0;
    internal bool TxToneOff => _toneEnabled[1] == 0;
    private volatile byte _satellite = 1, _split;
    private byte _dualwatch;
    private byte[] _offset = [0, 0x60, 0];
    public void SetRepeater(byte duplex) { _satellite = 0; _split = duplex; }
    public void SetOperatingMode(bool sat, bool split)
    {
        _split = split ? (byte)1 : (byte)0;
        _satellite = sat ? (byte)1 : (byte)0;
    }
    private byte _ptt;
    private readonly byte[] _modInputs = [0, 0];

    public byte[] Apply(byte[] command)
    {
        return command switch
        {
            [0x16, 0x47] => [0x16, 0x47, 1],
            [0x14, 0x0C] => [0x14, 0x0C, .. _cwSpeed],
            [0x14, 0x0C, _, _] => SetCwSpeed(command[2..]),
            [0x17, 0xFF] => StopCw(),
            [0x17, ..] => SendCw(command[1..]),
            [0x16, 0x5A] => [0x16, 0x5A, _satellite],
            [0x0F] when _satellite == 0 => [0x0F, _split],
            [0x0C] => [0x0C, .. _offset],
            [0x0D, _, _, _] => SetOffset(command[1..]),
            [0x16, 0x59] => [0x16, 0x59, _dualwatch],
            [0x16, 0x59, 0 or 1] => SetDualWatch(command[2]),
            [0x25, 0 or 1] when _satellite == 0 && _selected == 0 => [0x25, command[1], .. _frequency[_vfo ^ command[1]]],
            [0x25, 1, _, _, _, _, _] when _satellite == 0 && _selected == 0 => SetSplitFrequency(command),
            [0x26, 0 or 1] when _satellite == 0 && _selected == 0 => ReadVfoMode(command[1]),
            [0x26, 1, _, _, _] when _satellite == 0 && _selected == 0 => SetSplitMode(command),
            [7, 0 or 1] when _satellite == 0 => SelectVfo(command[1]),
            [0x1B, 0] => [0x1B, 0, .. _tones[SelectedIndex]],
            [0x1B, 0, _, _, _] => SetTone(command[2..]),
            [0x16, 0x42] => [0x16, 0x42, _toneEnabled[SelectedIndex]],
            [0x16, 0x42, 0 or 1] => SetToneEnabled(command[2]),
            [7, 0xD0] => Select(0),
            [7, 0xD1] => Select(1),
            [3] => [3, .. _frequency[SelectedIndex]],
            [5, _, _, _, _, _] => Set(_frequency, command[1..]),
            [4] => [4, .. _mode[SelectedIndex]],
            [6, _, _] => Set(_mode, command[1..]),
            [0x1A, 6] => [0x1A, 6, .. _data[SelectedIndex]],
            [0x1A, 6, _, _] => Set(_data, command[2..]),
            [0x1A, 5, 1, 0x15 or 0x16] => [.. command, _modInputs[command[3] - 0x15]],
            [0x1A, 5, 1, 0x15 or 0x16, _] => SetMod(command),
            [0x1C, 0] => [0x1C, 0, _ptt],
            [0x1C, 0, 0] => SetPtt(0),
            [0x1C, 0, 1] => SetPtt(1),
            _ => throw new InvalidDataException("Unexpected fake satellite CAT command: " +
                Convert.ToHexString(command))
        };
    }

    private byte[] SetOffset(byte[] value) { _offset = value; return [0xFB]; }
    private byte[] SetDualWatch(byte value) { _dualwatch = value; return [0xFB]; }

    private byte[] SetSplitFrequency(byte[] command)
    {
        _frequency[1 - _vfo] = command[2..];
        return [0xFB];
    }

    private byte[] SetSplitMode(byte[] command)
    {
        int index = 1 - _vfo;
        _mode[index] = [command[2], command[4] == 0 ? (byte)1 : command[4]];
        _data[index] = [command[3], command[4]];
        return [0xFB];
    }

    private byte[] Select(int band)
    {
        _selected = band;
        return [0xFB];
    }

    private byte[] Set(byte[][] values, byte[] data)
    {
        values[SelectedIndex] = data;
        return [0xFB];
    }

    private byte[] SetMod(byte[] command)
    {
        _modInputs[command[3] - 0x15] = command[4];
        return [0xFB];
    }

    private byte[] ReadVfoMode(byte relative)
    {
        int index = _vfo ^ relative;
        return [0x26, relative, _mode[index][0], _data[index][0], _mode[index][1]];
    }

    private byte[] SelectVfo(byte vfo) { _vfo = vfo; return [0xFB]; }
    private byte[] SetTone(byte[] value) { _tones[SelectedIndex] = value; ToneWrites++; return [0xFB]; }
    private byte[] SetToneEnabled(byte enabled) { _toneEnabled[SelectedIndex] = enabled; return [0xFB]; }

    private byte[] SetPtt(byte value)
    {
        if (_selected != 0 || (_satellite == 0 && _vfo != 0))
            throw new InvalidOperationException("Native CAT left SUB selected when keying.");
        if (value == 1 && _modInputs[_data[1][0]] != 5)
            throw new InvalidOperationException("TX was keyed without verified LAN MOD input.");
        _ptt = value;
        return [0xFB];
    }
}
