using System.Text;
using System.Text.RegularExpressions;

namespace SkyRoof.Telemetry;

public enum Arica2ResponseKind { Text, Saved, Renewed, Full, EmptySlot, EmptyMailbox, SlotList, Downloaded }
public sealed record Arica2SlotOwner(int Slot, string Callsign);
public sealed record Arica2MessageResponse(string Destination, string Text, Arica2ResponseKind Kind,
    int? Slot, string? Sender, string? Message, IReadOnlyList<Arica2SlotOwner> Owners);

/// <summary>ARICA-2 UI frames without FCS. Parse only recognized satellite responses;
/// an unclassified text may be a Parrot response but requires request context.</summary>
public static class Arica2MessageDecoder
{
    private static readonly Regex Saved = new(@"^saved '(?<msg>[^\r\n]{0,8})' at box: (?<id>\d{1,2})$", RegexOptions.CultureInvariant);
    private static readonly Regex Renewed = new(@"^your message is renewed\.?\s*'(?<msg>[^\r\n]{0,8})'\s*at\s+(?:box:\s*)?(?<id>\d{1,2})$", RegexOptions.CultureInvariant);
    private static readonly Regex Downloaded = new(@"^(?<call>[A-Z0-9]{1,6}):(?<msg>[^\r\n]{0,8})$", RegexOptions.CultureInvariant);
    private static readonly Regex Owner = new(@"^(?<call>[A-Z0-9]{1,6}) *_ *(?<id>\d{2})$", RegexOptions.CultureInvariant);

    public static Arica2MessageResponse? Decode(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 16 || frame[14] != 0x03 || frame[15] != 0xF0 ||
            (frame[6] & 1) != 0 || (frame[13] & 1) == 0) return null;
        string? destination = ReadCall(frame[..6]);
        string? source = ReadCall(frame.Slice(7, 6));
        if (destination == null || source != "JS1YSD") return null;
        var data = frame[16..];
        foreach (byte value in data)
            if (value != 0 && (value < 32 || value > 126)) return null;
        string text = Encoding.ASCII.GetString(data).TrimEnd('\0');
        return Classify(destination, text);
    }

    // The original ASCII groups, not a substring search, identify exact byte ranges.
    internal static IEnumerable<(string Name, string Value, int Offset, int Length)> DescribeWire(byte[] bytes)
    {
        if (Decode(bytes) is not { } response) yield break;
        yield return ("Destination", response.Destination, 0, 6);
        if (response.Text.Length > 0) yield return ("Message text", response.Text, 16, response.Text.Length);
        if (response.Kind is Arica2ResponseKind.Saved or Arica2ResponseKind.Renewed)
        {
            var match = (response.Kind == Arica2ResponseKind.Saved ? Saved : Renewed).Match(response.Text);
            yield return ("Sender", response.Destination, 0, 6);
            foreach (var field in Groups(match, 16, ("Slot", "id"), ("Message", "msg"))) yield return field;
        }
        else if (response.Kind == Arica2ResponseKind.Downloaded)
        {
            foreach (var field in Groups(Downloaded.Match(response.Text), 16, ("Sender", "call"), ("Message", "msg"))) yield return field;
        }
        else if (response.Kind == Arica2ResponseKind.SlotList)
        {
            int offset = 16;
            foreach (string item in response.Text[..^1].Split('|'))
            {
                var match = Owner.Match(item);
                string slot = match.Groups["id"].Value;
                foreach (var field in Groups(match, offset, ("Slot " + slot + " owner", "call"), ("Slot " + slot + " index", "id"))) yield return field;
                offset += item.Length + 1;
            }
        }
    }

    private static IEnumerable<(string Name, string Value, int Offset, int Length)> Groups(Match match, int offset,
        params (string Name, string Key)[] fields)
    {
        foreach (var field in fields)
        {
            var group = match.Groups[field.Key];
            if (group.Success && group.Length > 0) yield return (field.Name, group.Value, offset + group.Index, group.Length);
        }
    }

    private static string? ReadCall(ReadOnlySpan<byte> address)
    {
        Span<char> call = stackalloc char[6];
        int index = 0;
        foreach (byte encoded in address)
        {
            if ((encoded & 1) != 0) return null;
            char c = (char)(encoded >> 1);
            if (!(c is >= 'A' and <= 'Z' or >= '0' and <= '9' or ' ')) return null;
            call[index++] = c;
        }
        string value = new string(call).TrimEnd();
        return value.Length == 0 || value.Contains(' ') ? null : value;
    }

    public static Arica2MessageResponse Classify(string destination, string text)
    {
        Arica2MessageResponse Result(Arica2ResponseKind kind, int? slot = null, string? sender = null,
            string? message = null, IReadOnlyList<Arica2SlotOwner>? owners = null) =>
            new(destination, text, kind, slot, sender, message, owners ?? Array.Empty<Arica2SlotOwner>());

        foreach (var (regex, kind) in new[] { (Saved, Arica2ResponseKind.Saved), (Renewed, Arica2ResponseKind.Renewed) })
        {
            var match = regex.Match(text);
            if (match.Success && int.TryParse(match.Groups["id"].Value, out int id) && id is >= 1 and <= 20)
                return Result(kind, id, destination, match.Groups["msg"].Value);
        }
        if (text.TrimEnd('.') == "message_box is full now") return Result(Arica2ResponseKind.Full);
        if (text.TrimEnd('.') == "the cell is empty") return Result(Arica2ResponseKind.EmptySlot);
        if (text.TrimEnd('.') == "ARICA-2 has no message") return Result(Arica2ResponseKind.EmptyMailbox);

        if (text.EndsWith('|'))
        {
            var entries = new List<Arica2SlotOwner>();
            foreach (string entry in text[..^1].Split('|'))
            {
                var match = Owner.Match(entry);
                if (!match.Success || !int.TryParse(match.Groups["id"].Value, out int id) ||
                    id is < 1 or > 20 || entries.Any(e => e.Slot == id))
                    return Result(Arica2ResponseKind.Text);
                entries.Add(new(id, match.Groups["call"].Value));
            }
            if (entries.Count is >= 1 and <= 7)
                return Result(Arica2ResponseKind.SlotList, owners: entries.AsReadOnly());
        }
        var download = Downloaded.Match(text);
        if (download.Success)
            return Result(Arica2ResponseKind.Downloaded, sender: download.Groups["call"].Value,
                message: download.Groups["msg"].Value);
        return Result(Arica2ResponseKind.Text);
    }
}

public enum Arica2SlotState { Unknown, Occupied, Empty }
public sealed record Arica2MessageSlot(int Id, Arica2SlotState State, string? Callsign,
    string? Message, DateTimeOffset? ObservedUtc);

/// <summary>Observed slot state, not an assumed complete snapshot. Confirm fragments only
/// establish positive entries. Download/Parrot ambiguity is resolved by the pending request.</summary>
public sealed class Arica2Mailbox
{
    private readonly Arica2MessageSlot[] slots = Enumerable.Range(1, 20)
        .Select(id => new Arica2MessageSlot(id, Arica2SlotState.Unknown, null, null, null)).ToArray();

    public IReadOnlyList<Arica2MessageSlot> Snapshot() => Array.AsReadOnly(slots.ToArray());

    public bool Apply(Arica2MessageResponse response, string ownCall, Arica2MessageType request,
        int? requestedSlot, string? requestedMessage, DateTimeOffset observedUtc)
    {
        if (!string.Equals(response.Destination, ownCall, StringComparison.OrdinalIgnoreCase)) return false;
        void Set(int id, Arica2SlotState state, string? call, string? message) =>
            slots[id - 1] = new(id, state, call, message, observedUtc.ToUniversalTime());

        if (request == Arica2MessageType.Confirm)
        {
            if (response.Kind == Arica2ResponseKind.EmptyMailbox)
            {
                for (int id = 1; id <= 20; id++) Set(id, Arica2SlotState.Empty, null, null);
                return true;
            }
            if (response.Kind != Arica2ResponseKind.SlotList) return false;
            foreach (var owner in response.Owners)
            {
                var previous = slots[owner.Slot - 1];
                Set(owner.Slot, Arica2SlotState.Occupied, owner.Callsign,
                    previous.Callsign == owner.Callsign ? previous.Message : null);
            }
            return true;
        }
        if (request == Arica2MessageType.Upload)
        {
            if (response.Kind == Arica2ResponseKind.Full) return true;
            if (response.Kind is not (Arica2ResponseKind.Saved or Arica2ResponseKind.Renewed) ||
                response.Slot is not int id || id is < 1 or > 20 || response.Message != requestedMessage) return false;
            Set(id, Arica2SlotState.Occupied, response.Destination, response.Message);
            return true;
        }
        if (request == Arica2MessageType.Download && requestedSlot is int slot && slot is >= 1 and <= 20)
        {
            if (response.Kind == Arica2ResponseKind.EmptySlot) Set(slot, Arica2SlotState.Empty, null, null);
            else if (response.Kind == Arica2ResponseKind.Downloaded)
                Set(slot, Arica2SlotState.Occupied, response.Sender, response.Message);
            else return false;
            return true;
        }
        return request == Arica2MessageType.Parrot && response.Text == requestedMessage;
    }
}
