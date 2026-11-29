using System.Buffers.Binary;
using System.Diagnostics;
using SkyRoof.Remote.SignalBus;

namespace SkyRoof.Remote.Dsp;

public sealed partial class NativeDigitalLiveReceiver
{
    private async Task DecodeAsync()
    {
        using var decoder = new LiveDecoder(channels);
        await foreach (var work in queue.Reader.ReadAllAsync())
        {
            lock (gate) if (generation != work.Generation) continue;
            try
            {
                var decoded = decoder.Decode(work);
                if (work.Slot is null && decoded.Count == 0 && !decoder.ProgressDue) continue;
                long period = work.Slot?.Index ?? decoder.MskPeriod;
                lock (gate)
                    if (generation == work.Generation)
                        Publish(new { state = "decoded", mode = work.Config.Mode, messages = decoded,
                            stage = work.Slot?.IsPrefix == true ? "early" : work.Slot is null ? (decoded.Count == 0 ? "rx-progress" : "ping") : "final",
                            period, sourceGeneration = decoder.SourceGeneration, sourceEpoch = work.Slot?.Epoch ?? work.Frame?.StreamEpoch,
                            timing = work.Slot is null ? "msk-receiver-relative-seconds" : "estimated-publish-anchor",
                            utc = DateTimeOffset.FromUnixTimeSeconds(period * work.Geometry.Seconds) });
            }
            catch (Exception error) when (error is InvalidDataException or ArgumentException or DllNotFoundException or EntryPointNotFoundException)
            {
                decoder.Reset();
                lock (gate) if (generation == work.Generation)
                    Publish(new { state = "error", mode = work.Config.Mode, error = error.Message });
            }
        }
    }

    private sealed class LiveDecoder(int channels) : IDisposable
    {
        private NativeDigitalSlotDecoder? slotDecoder;
        private NativeMskReceiver? msk;
        private long generation = -1, lastPeriod = -1;
        private ulong epoch, next;
        private long mskPeriod = -1;
        private ulong lastProgress;
        internal long MskPeriod => mskPeriod;
        internal long SourceGeneration { get; private set; }
        internal bool ProgressDue { get; private set; }

        internal IReadOnlyList<Q65Decode> Decode(Work work)
        {
            if (generation != work.Generation) Reset();
            generation = work.Generation;
            if (work.Slot is { } slot)
            {
                if (slotDecoder is null || (slot.Index != lastPeriod && slot.Index != lastPeriod + 1))
                {
                    slotDecoder?.Dispose();
                    slotDecoder = new NativeDigitalSlotDecoder(work.Geometry);
                }
                lastPeriod = slot.Index;
                return slotDecoder.Decode(slot.Samples, slot.Index, usePrefixApi: work.Geometry.Mode == 0);
            }
            var frame = work.Frame ?? throw new InvalidDataException("Missing MSK144 PCM frame.");
            if (msk is null || epoch != frame.StreamEpoch || next != frame.FirstSampleIndex)
            {
                msk?.Dispose();
                msk = new NativeMskReceiver(work.Config.RxHz, work.Config.ToleranceHz);
                mskPeriod = -1;
                SourceGeneration++;
                lastProgress = frame.FirstSampleIndex;
            }
            epoch = frame.StreamEpoch;
            next = frame.FirstSampleIndex + (ulong)frame.SampleCount;
            var utc = DateTimeOffset.UtcNow - Stopwatch.GetElapsedTime(frame.MonotonicTimestampTicks);
            long period = utc.ToUnixTimeSeconds() / work.Geometry.Seconds;
            ProgressDue = mskPeriod != period || next - lastProgress >= 48000;
            if (ProgressDue) lastProgress = next;
            if (mskPeriod != period) { msk.NewPeriod(); mskPeriod = period; }
            return msk.Push(Mono(frame, channels));
        }

        private static short[] Mono(SignalFrame frame, int channels)
        {
            if (frame.SampleRate != 48000 || frame.Payload.Length != frame.SampleCount * channels * 2)
                throw new InvalidDataException("Invalid native digital PCM frame.");
            var samples = new short[frame.SampleCount];
            int at = 0;
            foreach (ref short sample in samples.AsSpan())
            {
                int value = BinaryPrimitives.ReadInt16LittleEndian(frame.Payload.AsSpan(at));
                if (channels == 2) value = (value + BinaryPrimitives.ReadInt16LittleEndian(frame.Payload.AsSpan(at + 2))) / 2;
                sample = (short)value;
                at += channels * 2;
            }
            return samples;
        }

        internal void Reset()
        {
            slotDecoder?.Dispose(); slotDecoder = null;
            msk?.Dispose(); msk = null;
            lastPeriod = -1; mskPeriod = -1;
            SourceGeneration++;
        }

        public void Dispose() => Reset();
    }
}
