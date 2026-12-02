using System.Diagnostics;
using System.Text.Json;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

internal sealed class AutoQsoJob : IDisposable
{
    private readonly object sync = new();
    private readonly CancellationTokenSource cancellation = new();
    private readonly AutoQsoStatus status;
    private long lastRenewal = Stopwatch.GetTimestamp();
    internal string Id => status.JobId;
    internal CancellationToken Token => cancellation.Token;
    internal Task? Execution { get; set; }

    internal AutoQsoJob(AutoQsoStart request)
    {
        status = new AutoQsoStatus
        {
            JobId = Guid.NewGuid().ToString("N"), Owner = request.Owner, Mode = request.Mode,
            State = "queued", Running = true, Detached = request.Detached,
            CredentialId = request.CredentialId, AuthorizationExpiresUtcMs = request.AuthorizationExpiresUtcMs
        };
        AutoQsoJournal.SaveStatus(status);
    }

    internal AutoQsoStatus Snapshot() { lock (sync) return status.Clone(); }
    internal void Renew() => Interlocked.Exchange(ref lastRenewal, Stopwatch.GetTimestamp());
    internal void Cancel() => cancellation.Cancel();

    internal bool AuthorizationExpired =>
        (!status.Detached && Stopwatch.GetElapsedTime(Interlocked.Read(ref lastRenewal)) > TimeSpan.FromSeconds(6)) ||
        (status.AuthorizationExpiresUtcMs > 0 &&
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() >= status.AuthorizationExpiresUtcMs);

    internal void EnsureAuthorized()
    {
        if (AuthorizationExpired) throw new InvalidOperationException("Automatic QSO authorization lease expired.");
        Token.ThrowIfCancellationRequested();
    }

    internal Task PublishAsync(string state, object payload)
    {
        lock (sync)
        {
            var next = status.Clone();
            next.State = state;
            next.LastSequence++;
            next.Running = state is not ("completed" or "attempts-exhausted" or "error" or "cancelled" or "interrupted");
            AutoQsoJournal.AddEvent(Id, new AutoQsoEvent
            {
                Sequence = next.LastSequence, UtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                State = state, Json = JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            });
            AutoQsoJournal.SaveStatus(next);
            status.State = next.State;
            status.LastSequence = next.LastSequence;
            status.Running = next.Running;
        }
        return Task.CompletedTask;
    }

    public void Dispose() => cancellation.Dispose();
}
