using System.Runtime.InteropServices;
using Serilog;
using VE3NEA;

namespace SkyRoof;

public partial class Ft4Sender
{
    internal StationRuntimeState? NativeRuntime { get; set; }
    internal bool NativeRunning => NativeRuntime is not null;
    internal EncodedReference? NativeEncoded { get; private set; }
    internal long NativeSlotNumber { get; private set; }
    internal bool NativeTransmissionCompleted { get; private set; }
    internal Func<int, CancellationToken, Task>? NativePrepareXit { get; set; }
    internal Action? NativeClearXit { get; set; }
    internal event Action<Exception>? NativeFailed;
    private CancellationTokenSource? nativeCancel;

    private void StartNativeWorker(SenderMode mode)
    {
        Stopping = false;
        var cancel = new CancellationTokenSource();
        nativeCancel = cancel;
        WorkerThread = new Thread(() => RunNative(mode, cancel.Token))
        {
            IsBackground = true,
            Name = "FT4 native Icom TX",
            Priority = ThreadPriority.Highest
        };
        WorkerThread.Start();
    }

    private void RunNative(SenderMode mode, CancellationToken token)
    {
        try
        {
            var runtime = NativeRuntime ?? throw new InvalidOperationException("Native Icom runtime unavailable.");
            if (mode == SenderMode.Tuning)
                RunNativeTransmission(runtime, DateTime.UtcNow.AddSeconds(2.5), true, token);
            else
                while (!token.IsCancellationRequested)
                {
                    SenderPhase = SendingStage.Idle;
                    var start = NextNativeSlot(DateTime.UtcNow, TxOdd);
                    WaitUntil(start.AddMilliseconds(PttOnMargin).AddSeconds(-2.5), token);
                    if (TxOdd != (((start.Ticks / TimeSpan.FromMilliseconds(7500).Ticks) & 1) != 0))
                        continue;
                    RunNativeTransmission(runtime, start.AddMilliseconds(PttOnMargin), false, token);
                }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            Log.Error(error, "Native Icom FT4 TX stopped");
            NativeFailed?.Invoke(error);
        }
        finally
        {
            SenderPhase = SendingStage.Idle;
            NativeClearXit?.Invoke();
        }
    }

    internal static DateTime NextNativeSlot(DateTime now, bool odd)
    {
        long period = TimeSpan.FromMilliseconds(7500).Ticks;
        long slot = now.Ticks / period;
        if ((slot & 1) != (odd ? 1 : 0)) slot++;
        var start = new DateTime(slot * period, DateTimeKind.Utc);
        if (start.AddMilliseconds(PttOnMargin) - now < TimeSpan.FromSeconds(2.5))
            start = start.AddSeconds(15);
        return start;
    }

    private IcomNativeWaveform ReserveNativeAudio(StationRuntimeState runtime, bool tune)
    {
        var capture = runtime.DirectLanMediaOwner?.Capture ??
            throw new IOException("Start authenticated Icom LAN/WLAN audio first.");
        if (tune)
            return capture.ReserveDigitalTone(() => (TxAudioFrequency - XitOffset, Soundcard.Volume));
        short[] pcm = new short[WaveformSampleCount];
        lock (lockObj)
        {
            NativeEncoded = LastEncoded;
            float gain = Soundcard.Volume;
            for (int i = 0; i < pcm.Length; i++)
                pcm[i] = (short)Math.Clamp(Math.Round(Waveform[i] * gain * 32767), -32768, 32767);
        }
        return capture.ReserveDigitalWaveform(MemoryMarshal.AsBytes(pcm.AsSpan()).ToArray());
    }

    private void RunNativeTransmission(StationRuntimeState runtime, DateTime target, bool tune, CancellationToken token)
    {
        var radio = runtime.CatControl.Tx ?? throw new IOException("Native FT4 requires an active TX CAT engine.");
        using var waveform = ReserveNativeAudio(runtime, tune);
        bool keyed = false, notified = false;
        NativeTransmissionCompleted = false;
        bool odd = TxOdd;
        NativeSlotNumber = target.AddMilliseconds(-PttOnMargin).Ticks / TimeSpan.FromMilliseconds(7500).Ticks;
        Slot.Utc = target.AddMilliseconds(-PttOnMargin);
        SenderPhase = SendingStage.Scheduled;
        try
        {
            int xit = tune ? XitOffset : NativeEncoded is { } encoded ? encoded.LogicalAudioHz - encoded.ActualAudioHz : XitOffset;
            NativePrepareXit?.Invoke(xit, token).GetAwaiter().GetResult();
            token.ThrowIfCancellationRequested();
            if (runtime.CwTransmit?.TxCatWritesFrozen == true || !radio.TryBeginTimedAudioPtt())
                throw new IOException("The TX CAT engine is already owned by another transmitter.");
            keyed = true;
            var requested = DateTime.UtcNow;
            while (!ConfirmedNativePtt(radio, requested))
            {
                token.ThrowIfCancellationRequested();
                if (DateTime.UtcNow >= target) throw new TimeoutException("FT4 PTT confirmation missed the slot.");
                token.WaitHandle.WaitOne(10);
            }
            WaitUntil(target, token);
            if (DateTime.UtcNow - target > TimeSpan.FromMilliseconds(80) || !ConfirmedNativePtt(radio, requested))
                throw new TimeoutException("FT4 AF start missed deadline or PTT was lost.");
            waveform.Start();
            SenderPhase = SendingStage.Sending;
            BeginTransmit(ref notified);
            while (!waveform.Completion.IsCompleted)
            {
                token.ThrowIfCancellationRequested();
                if (!tune && odd != TxOdd)
                {
                    ChangedDuringSlot = NativeSlotNumber;
                    return;
                }
                if (!ConfirmedNativePtt(radio, requested))
                    throw new IOException("FT4 transmit lost PTT readback.");
                if (!tune && DateTime.UtcNow > target.AddSeconds(Ft4Slot.TxLengthSeconds + 2))
                    throw new TimeoutException("FT4 audio output timed out.");
                token.WaitHandle.WaitOne(10);
            }
            if (waveform.Completion.GetAwaiter().GetResult() is Exception failure) throw failure;
            NativeTransmissionCompleted = true;
            token.WaitHandle.WaitOne(PttOffMargin);
        }
        catch
        {
            if (!tune) ChangedDuringSlot = NativeSlotNumber;
            throw;
        }
        finally
        {
            waveform.Stop();
            if (keyed) radio.EndTimedAudioPtt();
            SenderPhase = SendingStage.Idle;
            EndTransmitNoThrow(ref notified);
        }
    }

    private static bool ConfirmedNativePtt(CatControlEngine radio, DateTime requested) =>
        radio.Ptt && radio.PttMayBeOwnedByApplication &&
        radio.LastPttOnHardwareReadbackUtc >= requested &&
        DateTime.UtcNow - radio.LastPttOnHardwareReadbackUtc < TimeSpan.FromMilliseconds(1500);

    private static void WaitUntil(DateTime utc, CancellationToken token)
    {
        while (DateTime.UtcNow < utc)
        {
            token.ThrowIfCancellationRequested();
            token.WaitHandle.WaitOne(5);
        }
        token.ThrowIfCancellationRequested();
    }
}
