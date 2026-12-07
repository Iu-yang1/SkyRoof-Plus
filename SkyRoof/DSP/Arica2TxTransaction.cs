namespace SkyRoof.Telemetry;

public enum Arica2MissionMode { Image, Message }
public enum Arica2TransactionState { Waiting, Transmitting, AwaitingResponse, ResponseObserved, TimedOut, Cancelled, Failed }

public sealed record Arica2MissionWindow(string PassId, Arica2MissionMode Mode, DateTimeOffset StartUtc, DateTimeOffset EndUtc)
{
    public bool Contains(DateTimeOffset start, TimeSpan duration) =>
        duration >= TimeSpan.Zero && start >= StartUtc && start <= EndUtc && duration <= EndUtc - start;
}

public sealed record Arica2TxRequest(string PassId, string Callsign, Arica2MissionMode Mode,
    int? GroupIndex = null, Arica2MessageType? MessageType = null, int Slot = 0)
{
    public string Message { get; init; } = "";
    public byte[] Encode() => Mode switch
    {
        Arica2MissionMode.Image when GroupIndex is int group && MessageType == null =>
            Arica2Protocol.ImageRequest(Callsign, group),
        Arica2MissionMode.Message when GroupIndex == null && MessageType is Arica2MessageType type =>
            Arica2Protocol.MessageRequest(Callsign, type, Slot, Message),
        _ => throw new InvalidOperationException("The request does not match its mission mode.")
    };
}

/// <summary>One operator request. All methods run on the Station owner thread.
/// No method keys a radio; the caller must acquire the existing TX lease before TryBegin,
/// release PTT and restore RX before marking the transmission complete, and acknowledge
/// a transmitting cancellation only after the backend has actually stopped.</summary>
public sealed class Arica2TxTransaction
{
    private readonly byte[] payload;
    private readonly HashSet<int> observedPackets = new();
    private DateTimeOffset? responseDeadline;
    private int observedResponses;
    public Arica2TxRequest Request { get; }
    public Arica2TransactionState State { get; private set; } = Arica2TransactionState.Waiting;
    public bool StopRequested { get; private set; }
    public int ObservedPackets => observedPackets.Count;
    public int ObservedResponses => observedResponses;
    public string? FailureReason { get; private set; }
    public byte[] Payload() => payload.ToArray();

    public Arica2TxTransaction(Arica2TxRequest request)
    {
        Request = request with { Callsign = request.Callsign.Trim().ToUpperInvariant() };
        payload = Request.Encode();
    }

    public bool TryBegin(string activePassId, Arica2MissionWindow mission, DateTimeOffset now,
        TimeSpan expectedOnAir, DateTimeOffset receiveWindowEnd, bool channelIdle)
    {
        if (State != Arica2TransactionState.Waiting) return false;
        if (activePassId != Request.PassId)
        {
            State = Arica2TransactionState.Cancelled;
            return false;
        }
        if (mission.PassId != Request.PassId || mission.Mode != Request.Mode ||
            !mission.Contains(now, expectedOnAir) || expectedOnAir <= TimeSpan.Zero ||
            !channelIdle || receiveWindowEnd < now || expectedOnAir > receiveWindowEnd - now) return false;
        State = Arica2TransactionState.Transmitting;
        return true;
    }

    // Called only after the backend reports actual completion and releases PTT.
    public void MarkTransmitted(DateTimeOffset now, TimeSpan responseTimeout)
    {
        if (State != Arica2TransactionState.Transmitting) throw new InvalidOperationException("No active TX.");
        if (responseTimeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(responseTimeout));
        if (StopRequested) { State = Arica2TransactionState.Cancelled; return; }
        responseDeadline = now + responseTimeout;
        State = Arica2TransactionState.AwaitingResponse;
    }

    public bool ObserveImagePacket(int packetId, bool newlyAccepted, DateTimeOffset now)
    {
        if (!CanObserve(now) || Request.Mode != Arica2MissionMode.Image ||
            Request.GroupIndex is not int group || !newlyAccepted ||
            packetId <= group * 25 || packetId > (group + 1) * 25) return false;
        // Co-channel passive reception is evidence of useful data, not proof of causation.
        return observedPackets.Add(packetId);
    }

    public bool ObserveMessage(Arica2MessageResponse response, Arica2Mailbox mailbox, DateTimeOffset now)
    {
        if (!CanObserve(now) || Request.Mode != Arica2MissionMode.Message ||
            Request.MessageType is not Arica2MessageType type) return false;
        if (!mailbox.Apply(response, Request.Callsign, type, Request.Slot, Request.Message, now)) return false;
        observedResponses++;
        // Confirm can arrive in up to three frames. Do not close on the first fragment.
        if (type != Arica2MessageType.Confirm || response.Kind == Arica2ResponseKind.EmptyMailbox)
            State = Arica2TransactionState.ResponseObserved;
        return true;
    }

    private bool CanObserve(DateTimeOffset now) =>
        State == Arica2TransactionState.AwaitingResponse && responseDeadline is DateTimeOffset deadline && now < deadline;

    public void Tick(DateTimeOffset now)
    {
        if (State == Arica2TransactionState.AwaitingResponse && responseDeadline is DateTimeOffset deadline && now >= deadline)
            State = observedPackets.Count > 0 || observedResponses > 0
                ? Arica2TransactionState.ResponseObserved : Arica2TransactionState.TimedOut;
    }

    public void Stop()
    {
        if (State is Arica2TransactionState.Waiting or Arica2TransactionState.AwaitingResponse)
            State = Arica2TransactionState.Cancelled;
        else if (State == Arica2TransactionState.Transmitting)
            StopRequested = true;
    }

    public void MarkStopped()
    {
        if (State != Arica2TransactionState.Transmitting || !StopRequested)
            throw new InvalidOperationException("No transmitting cancellation is pending.");
        State = Arica2TransactionState.Cancelled;
    }

    // A failed backend must release its lease and restore RX before reporting failure.
    public void MarkFailed(string reason)
    {
        if (State != Arica2TransactionState.Transmitting) throw new InvalidOperationException("No active TX.");
        FailureReason = reason;
        State = Arica2TransactionState.Failed;
    }
}
