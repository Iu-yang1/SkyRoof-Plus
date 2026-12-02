using System.Globalization;

namespace SkyRoof.Remote.Device;

public sealed partial class RadioCatBackend
{
    internal bool SupportsHamlibParameters => dialect is CatDialect.Rigctld or CatDialect.RigctldSplit;

    internal async Task<string> AccessHamlibParameterAsync(string parameter, string? value, CancellationToken token)
    {
        var parts = parameter.Split(':', 2);
        if (parts.Length != 2) throw new ArgumentException("Use HAMLIB_LEVEL:<token> or HAMLIB_FUNC:<token>.");
        string read = parts[0] switch
        {
            "HAMLIB_LEVEL" => "l",
            "HAMLIB_FUNC" => "u",
            "HAMLIB_PARM" => "p",
            _ => throw new ArgumentException("Unknown Hamlib parameter group.")
        };
        string name = parts[1];
        string write = read.ToUpperInvariant();
        if (name is "READABLE" or "WRITABLE")
        {
            if (value is not null) throw new ArgumentException("Capability lists are read-only.");
            return await ReadHamlibCapabilitiesAsync(name == "READABLE" ? read : write, token);
        }
        if (name.Length == 0 || !name.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '_'))
            throw new ArgumentException("Invalid Hamlib parameter token.");
        if (value is not null)
        {
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ||
                !double.IsFinite(number) || (read == "u" && number is not (0 or 1)))
                throw new ArgumentException("Enter a finite Hamlib value; functions use 0 or 1.");
            await link.WriteAsync(write + " " + name + " " + number.ToString("R", CultureInfo.InvariantCulture), token);
        }
        string actual = await link.ReadStringAsync(read + " " + name, token);
        if (actual.StartsWith("RPRT ", StringComparison.Ordinal))
            throw new IOException("Hamlib rejected parameter " + name + ": " + actual);
        return actual;
    }

    private async Task<string> ReadHamlibCapabilitiesAsync(string command, CancellationToken token)
    {
        string reply = await link.ReadStringAsync(command + " ?", token);
        if (reply.StartsWith("RPRT ", StringComparison.Ordinal))
            throw new IOException("Hamlib capability query rejected: " + reply);
        return reply;
    }
}
