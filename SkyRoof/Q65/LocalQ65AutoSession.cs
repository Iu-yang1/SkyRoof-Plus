using SkyRoof.Remote.Dsp;
using SkyRoof.Remote.Foundation.Digital;

namespace SkyRoof;

// Transport-independent operator session. Only an exact opposite-parity RX
// window can advance the sequence; late TX is deferred, never replayed.
internal static class LocalQ65AutoSession
{
    internal sealed record Options(long MinimumSlot = 0, Func<bool>? ContinueAutomatic = null,
        Action<Ft4QsoSequence>? OnProgress = null);

    internal static async Task RunAsync(Ft4QsoSequence sequence, int attempts,
        Func<string, long, CancellationToken, Task<long>> transmit,
        Func<long, CancellationToken, Task<Q65Decode[]?>> receive,
        Action<string> status, CancellationToken token) =>
        await RunAsync(sequence, attempts, new(transmit, receive, status), token);

    internal sealed record Transport(Func<string, long, CancellationToken, Task<long>> Transmit,
        Func<long, CancellationToken, Task<Q65Decode[]?>> Receive, Action<string> Status);

    internal static async Task RunAsync(Ft4QsoSequence sequence, int attempts, Transport transport,
        CancellationToken token, Options? options = null)
    {
        long next = options?.MinimumSlot ?? 0;
        while (!sequence.Finished)
        {
            token.ThrowIfCancellationRequested();
            if (options?.ContinueAutomatic?.Invoke() == false) return;
            options?.OnProgress?.Invoke(sequence);
            string message = sequence.Message ?? throw new InvalidOperationException("No Q65 message.");
            transport.Status($"{sequence.Stage}: {message}");
            long slot = await transport.Transmit(message, next, token);
            if (slot < next || (next > 0 && (slot - next) % 2 != 0))
                throw new InvalidDataException("Q65 TX returned an invalid UTC slot.");
            sequence.Sent();
            if (options?.ContinueAutomatic?.Invoke() == false) return;
            if (sequence.Finished) break;
            bool received = false;
            for (int miss = 0; miss < attempts; miss++)
            {
                long rx = checked(slot + 1 + 2L * miss);
                transport.Status($"Waiting for RX slot {rx}");
                var rows = await transport.Receive(rx, token);
                if (options?.ContinueAutomatic?.Invoke() == false) return;
                if (rows is null) continue;
                sequence.Observe(rows.Select(ParseContact).OfType<Ft4DecodedContact>());
                sequence.FinishReceiveWindow();
                if (options?.ContinueAutomatic?.Invoke() != false) options?.OnProgress?.Invoke(sequence);
                next = rx + 1;
                received = true;
                break;
            }
            if (!received) throw new TimeoutException("No complete Q65 receive window.");
        }
        transport.Status(sequence.Stage == Ft4Exchange.Complete
            ? $"QSO complete: {sequence.Peer}, sent {sequence.ReportSent}, received {sequence.ReportReceived}"
            : "QSO attempt limit reached.");
    }

    internal static Ft4DecodedContact? ParseContact(Q65Decode row)
    {
        if (!float.IsFinite(row.SnrDb)) return null;
        var text = row.Text.Trim().ToUpperInvariant();
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3 || parts[0] == "CQ" || text.Contains('?') || text.Contains("...", StringComparison.Ordinal))
            return null;
        return new(parts[0].Trim('<', '>'), parts[1].Trim('<', '>'), parts[2],
            (int)Math.Clamp(Math.Round(row.SnrDb), -50, 50));
    }
}
