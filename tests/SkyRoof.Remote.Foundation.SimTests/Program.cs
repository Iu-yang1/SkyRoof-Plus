using SkyRoof.Remote.Foundation.Media;
using SkyRoof.Remote.Foundation.Signals;
using SkyRoof.Remote.Foundation.Timing;
using SkyRoof.Remote.Foundation.Transmission;

var radio = new RadioTxConfiguration("ic9700", "USB", "LAN", 435_650_000);
var count = 0;
void Test(string title, Action body)
{
    body();
    count++;
    Console.WriteLine("[PASS] " + title);
}
void Check(bool value)
{
    if (!value) throw new InvalidOperationException("Simulation failed.");
}
void Reject(Action work)
{
    try { work(); } catch (InvalidOperationException) { return; }
    throw new InvalidOperationException("Expected invalid operation.");
}

Test("Dedicated monotonic PCM wait respects deadline and cancellation", () =>
{
    long target = StationMonotonicClock.Now + 40_000_000;
    Task.Factory.StartNew(() =>
    {
        Check(!Thread.CurrentThread.IsThreadPoolThread);
        StationMonotonicClock.WaitUntil(target, CancellationToken.None);
        Check(StationMonotonicClock.Now >= target);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        try
        {
            StationMonotonicClock.WaitUntil(StationMonotonicClock.Now + 1_000_000_000, cancel.Token);
            throw new InvalidOperationException("Cancelled wait returned normally.");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).GetAwaiter().GetResult();
});
Test("Opt-in archive retention preserves unfinished and foreign data", ArchiveRetentionTests.Run);
Test("IC-9700 radio parameters and scope readback", RadioParameterTests.Run);
Test("IC-705 native UDP parameter and session recovery", IcomLanIc705SessionTests.Run);
Test("SDR rational complex channelizer anti-aliasing", IqChannelizerProbe.Run);
Test("Offline IQ recording reader", ReplayIqReaderProbe.Run);
Test("Replay rational resampling", IqChannelizerProbe.RunReplay);
Test("Replay multistage SIMD channelizer", IqChannelizerProbe.RunMultistage);
Test("Replay continuous segments and shared IQ read pool", ReplaySharedSourceProbe.Run);
Test("Replay task lifecycle", ReplayRunControlProbe.Run);
Test("Replay frequency track and full-range spectrum", ReplayAnalysisProbe.Run);

Test("FT4 automatic exchange locks peer, rejects unrelated and stale progression, completes after TX", () =>
{
    var qso = new SkyRoof.Remote.Foundation.Digital.Ft4QsoSequence("K1ABC", "FN42", "", 3);
    Check(qso.Message == "CQ K1ABC FN42");
    qso.Sent();
    qso.Observe([new("OTHER", "W2XYZ", "FN31", 20), new("K1ABC", "W1XYZ", "FN31", -12)]);
    Check(qso.Peer == "W1XYZ" && qso.Message == "W1XYZ K1ABC -12");
    qso.Sent();
    qso.Observe([new("K1ABC", "W2XYZ", "R-05", 30), new("K1ABC", "W1XYZ", "R-08", -10)]);
    Check(qso.Message == "W1XYZ K1ABC RR73" && qso.ReportReceived == -8 && qso.ReportSent == -12);
    qso.Sent();
    qso.Observe([new("K1ABC", "W1XYZ", "-08", -5)]);
    Check(qso.Message == "W1XYZ K1ABC RR73");
    qso.Observe([new("K1ABC", "W1XYZ", "73", -5)]);
    Check(qso.Finished && qso.Stage == SkyRoof.Remote.Foundation.Digital.Ft4Exchange.Complete);
});
Test("FT4 directed exchange confirms final 73 only after completed transmission and honors retries", () =>
{
    var qso = new SkyRoof.Remote.Foundation.Digital.Ft4QsoSequence("K1ABC", "FN42", "W1XYZ", 2);
    qso.Sent();
    qso.Observe([new("K1ABC", "W1XYZ", "-09", -15)]);
    Check(qso.Message == "W1XYZ K1ABC R-15");
    qso.Sent();
    qso.Observe([new("K1ABC", "W1XYZ", "RR73", -8)]);
    Check(!qso.Finished && qso.Message == "W1XYZ K1ABC 73");
    qso.Sent();
    Check(qso.Finished);
    var empty = new SkyRoof.Remote.Foundation.Digital.Ft4QsoSequence("K1ABC", "FN42", "", 1);
    empty.Sent();
    empty.FinishReceiveWindow();
    Check(empty.Stage == SkyRoof.Remote.Foundation.Digital.Ft4Exchange.Exhausted);
});
Test("Q65 standard weak-signal reports and same-parity deferral", () =>
{
    var qso = SkyRoof.Remote.Foundation.Digital.Ft4QsoSequence.ForQ65("K1ABC", "FN42", "W1XYZ", 3);
    qso.Sent();
    qso.Observe([new("K1ABC", "W1XYZ", "-42", -40)]);
    Check(qso.Message == "W1XYZ K1ABC R-40");
    qso.Sent();
    Check(qso.ReportSent == -40 && qso.ReportReceived == -42);
    long slot = SkyRoof.Remote.Foundation.Digital.Q65SlotTiming.Select(120_000_000_000L, 60, 12000, 0, false, 2);
    Check(slot == 4);
    Check(SkyRoof.Remote.Foundation.Digital.Q65SlotTiming.Target(slot, 60, 12000, 0) == 241_000_000_000L);
});
Test("Native FT8 and MSK144 exchange reports and UTC slot parity", () =>
{
    var ft8 = SkyRoof.Remote.Foundation.Digital.Ft4QsoSequence.ForFt8("K1ABC", "FN42", "W1XYZ", 3);
    ft8.Sent();
    ft8.Observe([new("K1ABC", "W1XYZ", "-28", -30)]);
    Check(ft8.Message == "W1XYZ K1ABC R-30");
    var msk = SkyRoof.Remote.Foundation.Digital.Ft4QsoSequence.ForMsk144("K1ABC", "FN42", "W1XYZ", 3);
    msk.Sent();
    msk.Observe([new("K1ABC", "W1XYZ", "-08", -20)]);
    Check(msk.Message == "W1XYZ K1ABC R-08");
    foreach (int seconds in new[] { 5, 10, 15, 30, 120 })
    {
        long target = SkyRoof.Remote.Foundation.Digital.NativeDigitalSlotTiming.Next(123_000_000_000L, seconds, 0, 0, true);
        Check(target >= 126_000_000_000L && target / (seconds * 1_000_000_000L) % 2 == 1);
    }
});
Test("FT4 native fixed-width receive record parses calls and SNR", () =>
{
    string line = "123456 " + "-12" + "  0.1 1500 +  " + "K1ABC W1XYZ FN31";
    var parsed = SkyRoof.Remote.Foundation.Digital.Ft4NativeContactParser.Parse(line);
    Check(parsed is { To: "K1ABC", From: "W1XYZ", Exchange: "FN31", Snr: -12 });
});

Test("PTT initial assertion, takeover, stale release and final RX", () =>
{
    var tx = new TransmitCoordinator();
    Check(tx.BeginManual("a", "operator-a", radio).Action == RfAction.Assert);
    var b = tx.BeginManual("b", "operator-b", radio);
    Check(b.Action == RfAction.Keep && b.ClearPreviousAudio && b.Current?.Epoch == 2);
    Check(!tx.ReleaseManual("a", "operator-a").Changed);
    Check(tx.Current?.OwnerSessionId == "operator-b");
    Check(tx.ReleaseManual("b", "operator-b").Action == RfAction.Release);
    Check(tx.Current is null);
});
Test("Changing radio mode requires hardware reconfiguration", () =>
{
    var tx = new TransmitCoordinator();
    tx.BeginManual("a", "a", radio);
    Check(tx.BeginManual("b", "b", radio with { Mode = "FM" }).Action == RfAction.Reconfigure);
});
Test("Repeated manual request is idempotent", () =>
{
    var tx = new TransmitCoordinator();
    tx.BeginManual("a", "a", radio);
    Check(!tx.BeginManual("a", "a", radio).Changed && tx.Current?.Epoch == 1);
});
Test("Digital TX preempted, future automation paused but RX independent", () =>
{
    var tx = new TransmitCoordinator();
    Check(tx.BeginDigital("slot1", radio).Changed);
    var takeover = tx.BeginManual("a", "operator-a", radio);
    Check(takeover.InterruptedDigital && takeover.DigitalAutomationPaused);
    Check(!tx.CompleteDigital("slot1").Changed);
    tx.ReleaseManual("a", "operator-a");
    Check(tx.Current is null && tx.DigitalAutomationPaused);
    Check(!tx.BeginDigital("slot2", radio).Changed);
    tx.EnableDigitalAutomation();
    Check(tx.BeginDigital("slot2", radio).Changed);
});
Test("Optional automation resume never replays interrupted slot", () =>
{
    var tx = new TransmitCoordinator(resumeDigitalAfterManual: true);
    tx.BeginDigital("slot1", radio);
    tx.BeginManual("a", "a", radio);
    tx.ReleaseManual("a", "a");
    Check(tx.Current is null && !tx.DigitalAutomationPaused);
});
Test("Stale disconnect cannot release another operator", () =>
{
    var tx = new TransmitCoordinator();
    tx.BeginManual("a", "a", radio);
    tx.BeginManual("b", "b", radio);
    Check(!tx.Disconnect("a").Changed);
    Check(tx.Disconnect("b").Action == RfAction.Release);
});
Test("STOP and restart do not restore manual TX", () =>
{
    var tx = new TransmitCoordinator();
    tx.BeginManual("a", "a", radio);
    Check(tx.StopAll().Action == RfAction.Release);
    tx.BeginManual("b", "b", radio);
    Check(tx.RecoverAfterRestart().Action == RfAction.Release);
    Check(tx.Current is null);
});
Test("Parallel operator actions serialize and preserve latest transaction", () =>
{
    var tx = new TransmitCoordinator();
    Parallel.For(0, 128, i => tx.BeginManual("tx" + i, "session" + i, radio));
    var owner = tx.Current ?? throw new InvalidOperationException();
    Parallel.For(0, 128, i => {
        if ("tx" + i != owner.TransactionId) tx.ReleaseManual("tx" + i, "session" + i);
    });
    Check(tx.Current?.TransactionId == owner.TransactionId);
    Check(tx.ReleaseManual(owner.TransactionId, owner.OwnerSessionId).Action == RfAction.Release);
});
Test("Opus uses Audio Track; PCM uses DataChannel", () =>
{
    var caps = new MediaCapabilities(true, true, true, true);
    Check(TransportSelector.ChooseInitial(MediaCodec.Opus, caps) == MediaTransport.AudioTrack);
    Check(TransportSelector.ChooseInitial(MediaCodec.Pcm16, caps) == MediaTransport.DataChannel);
    Check(TransportSelector.ChooseInitial(MediaCodec.Float32, caps) == MediaTransport.DataChannel);
});
Test("ICE failure returns WSS, media-specific failure returns RTC Data", () =>
{
    var caps = new MediaCapabilities(true, true, true, true);
    Check(TransportSelector.ChooseFallback(MediaCodec.Opus, MediaTransport.AudioTrack,
        MediaFailure.IceUnavailable, caps) == MediaTransport.WebSocket);
    Check(TransportSelector.ChooseFallback(MediaCodec.Opus, MediaTransport.AudioTrack,
        MediaFailure.TrackNegotiation, caps) == MediaTransport.DataChannel);
    Check(TransportSelector.ChooseFallback(MediaCodec.Pcm16, MediaTransport.DataChannel,
        MediaFailure.IceUnavailable, caps) == MediaTransport.WebSocket);
    Check(TransportSelector.ChooseFallback(MediaCodec.Pcm16, MediaTransport.WebSocket,
        MediaFailure.WebSocketCongested, caps) == MediaTransport.DataChannel);
    Check(TransportSelector.ChooseInitial(MediaCodec.Opus,
        new MediaCapabilities(false, false, false, false)) is null);
});
Test("SAP/1 audio binary header round-trip and size", () =>
{
    var original = new AudioFrameHeader { Codec = 2, Flags = 7, StreamId = 9, StreamEpoch = 12, Sequence = 1001, FirstSampleIndex = 48000, UtcNanoseconds = 123456789, SampleRate = 48000, SamplesPerChannel = 480, Channels = 1, PayloadLength = 960 };
    var bytes = new byte[AudioFrameHeader.Size + 960];
    original.Write(bytes);
    Check(bytes[0] == (byte)'S' && bytes[1] == (byte)'A'
        && bytes[2] == (byte)'P' && bytes[3] == (byte)'1');
    Check(AudioFrameHeader.Size == 52);
    Check(AudioFrameHeader.TryRead(bytes, out var parsed) && parsed == original);
});
Test("SAP/1 rejects truncation and unknown version", () =>
{
    var header = new AudioFrameHeader { Codec = 1, Flags = 0, StreamId = 1, StreamEpoch = 1, Sequence = 1, FirstSampleIndex = 0, UtcNanoseconds = 10, SampleRate = 48000, SamplesPerChannel = 480, Channels = 1, PayloadLength = 10 };
    var bytes = new byte[AudioFrameHeader.Size + 10];
    header.Write(bytes);
    Check(!AudioFrameHeader.TryRead(bytes.AsSpan(0, 40), out _));
    bytes[4] = 2;
    Check(!AudioFrameHeader.TryRead(bytes, out _));
    bytes[4] = 1;
    Check(!AudioFrameHeader.TryRead(bytes.AsSpan(0, bytes.Length - 1), out _));
});
Test("Ten thousand sequential audio blocks preserve sample continuity", () =>
{
    var packet = new byte[AudioFrameHeader.Size];
    for (ulong i = 0; i < 10000; i++)
    {
        var h = new AudioFrameHeader { Codec = 1, Flags = 0, StreamId = 2, StreamEpoch = 10, Sequence = i, FirstSampleIndex = i * 480, UtcNanoseconds = (long)i * 10_000_000, SampleRate = 48000, SamplesPerChannel = 480, Channels = 1, PayloadLength = 0 };
        h.Write(packet);
        Check(AudioFrameHeader.TryRead(packet, out var parsed));
        Check(parsed.Sequence == i && parsed.FirstSampleIndex == i * 480);
    }
});
Test("Timestamped job arm and monotonic start time", () =>
{
    var scheduler = new TimedTxScheduler();
    var id = Guid.NewGuid();
    scheduler.Seal(id, "operator", 10_100, 48000, 48000, new string('a', 64));
    var clock = new StationClockAnchor(10_000, 500);
    var armed = scheduler.Arm(id, clock, 510, 50);
    Check(armed.ArmedMonotonicNanoseconds == 600);
    Reject(() => scheduler.Start(id, 599));
    Check(scheduler.Start(id, 600).Status == TimedTxStatus.Started);
    Check(scheduler.Complete(id).Status == TimedTxStatus.Completed);
});
Test("Timestamped duplicate ID with different content rejected", () =>
{
    var scheduler = new TimedTxScheduler();
    var id = Guid.NewGuid();
    var hash = new string('b', 64);
    var first = scheduler.Seal(id, "operator", 10_100, 12_000, 120, hash);
    Check(scheduler.Seal(id, "operator", 10_100, 12_000, 120, hash) == first);
    Reject(() => scheduler.Seal(id, "operator", 10_101, 12_000, 120, hash));
    Reject(() => scheduler.Arm(id, new StationClockAnchor(10_000, 500), 590, 20));
});
Test("Restart retains future jobs but never replays expired or started jobs", () =>
{
    var scheduler = new TimedTxScheduler();
    var clock = new StationClockAnchor(10_000, 500);
    var future = Guid.NewGuid();
    var expired = Guid.NewGuid();
    var started = Guid.NewGuid();
    scheduler.Seal(future, "operator", 10_200, 48000, 480, new string('c', 64));
    scheduler.Seal(expired, "operator", 10_050, 48000, 480, new string('d', 64));
    scheduler.Seal(started, "operator", 10_100, 48000, 480, new string('e', 64));
    scheduler.Arm(future, clock, 510, 5);
    scheduler.Arm(started, clock, 510, 5);
    scheduler.Start(started, 600);
    var jobs = scheduler.Recover(clock, 620);
    Check(jobs.Count == 1 && jobs[0].Id == future);
    Check(scheduler.Get(expired).Status == TimedTxStatus.Expired);
    Check(scheduler.Get(started).Status == TimedTxStatus.Cancelled);
    Check(scheduler.Get(future).Status == TimedTxStatus.Sealed);
});
WorkspaceTests.Run();
WaveformTests.Run();
IcomLanPacketTests.Run();
IcomLanControlTests.Run();
IcomLanNetworkSessionTests.Run();
IcomLanAudioSocketTests.Run();
IcomLanFrameClockTests.Run();
IcomLanCivQueryTests.Run();
IcomLanCivWriteTests.Run();
IcomLanTxAudioTests.Run();
IcomLanRfScopeTests.Run();
Console.WriteLine($"PASS: {count} deterministic foundation simulation groups + Workspace.");
