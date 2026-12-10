using System.Text.RegularExpressions;
using SkyRoof.Remote.Dsp;
using SkyRoof.Remote.Foundation.Digital;
using VE3NEA;

namespace SkyRoof;

internal sealed record Q65DecodeSelection(string Peer, string? Grid, int NextMessage, bool OddTransmit, Ft4DecodedContact? InitialContact)
{
    internal static Q65DecodeSelection? From(Q65Decode row, string own, long slot)
    {
        if (!float.IsFinite(row.FrequencyHz) || !float.IsFinite(row.SnrDb)) return null;
        string text = row.Text.Trim().ToUpperInvariant();
        if (text.Contains('?') || text.Contains("...", StringComparison.Ordinal)) return null;
        string[] fields = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length < 3) return null;
        string local = own.Trim().ToUpperInvariant();
        bool cq = fields[0] == "CQ";
        if (cq && fields.Length is not (3 or 4) || !cq && fields.Length != 3) return null;
        string peer = (cq ? fields[^2] : fields[1]).Trim('<', '>');
        if (peer == local || !Utils.CallsignRegex.IsMatch(peer)) return null;
        string exchange = fields[^1];
        bool grid = Regex.IsMatch(exchange, "^[A-R]{2}[0-9]{2}$");
        var directed = !cq && fields[0].Trim('<', '>') == local ? LocalQ65AutoSession.ParseContact(row) : null;
        int next = directed == null ? 0 : NextMessageIndex(exchange, grid);
        return new(peer, grid ? exchange : null, next, (slot & 1) == 0, directed);
    }

    private static int NextMessageIndex(string exchange, bool grid)
    {
        if (grid) return 1;
        if (Regex.IsMatch(exchange, "^[+-][0-9]{2}$")) return 2;
        if (Regex.IsMatch(exchange, "^R[+-][0-9]{2}$")) return 3;
        return exchange is "RRR" or "RR73" or "73" ? 4 : 0;
    }
}
