using System.Buffers.Binary;
using System.Security.Cryptography;
using SkyRoof.Remote.Dsp;
using SkyRoof.Remote.SignalBus;

if (!OperatingSystem.IsWindows())
    throw new PlatformNotSupportedException("DSP SignalBus uses Windows shared memory.");
if (args is ["--telemetry-public-audio-test", var audioCorpus, var evidenceReport])
{
    TelemetryCommand.VerifyPublicAudio(audioCorpus, evidenceReport);
    return;
}
if (args is ["--telemetry-recorded-test", var directory])
{
    TelemetryCommand.VerifyRecordedAudio(directory);
    return;
}
if (args is ["--telemetry-replay-concurrent-benchmark", var concurrentRequest, var concurrentSource, var concurrentRoot, var concurrentChannels])
{
    await ReplayConcurrentBenchmark.RunAsync(concurrentRequest, concurrentSource, concurrentRoot, int.Parse(concurrentChannels, System.Globalization.CultureInfo.InvariantCulture));
    return;
}
if (args is ["--telemetry-replay-benchmark", var benchmarkRequest, var benchmarkSource, var benchmarkArchive])
{
    await TelemetryReplayBenchmark.RunAsync(benchmarkRequest, benchmarkSource, benchmarkArchive);
    return;
}
if (args is ["--telemetry-reparse", var archive, var destination, .. var definitionArgs] && definitionArgs.Length <= 1)
{
    long count = await TelemetryFrameReparse.RunAsync(archive, destination, definitionArgs.SingleOrDefault(), CancellationToken.None);
    Console.WriteLine($"Reparsed {count} frames.");
    return;
}
if (args is ["--telemetry-replay-test", var replayCorpus])
{
    await TelemetryReplaySelfTest.RunAsync(replayCorpus);
    return;
}
if (args is ["--telemetry-media-test", var corpus])
{
    TelemetryMediaSelfTest.Run(corpus);
    return;
}
if (args is ["--check-mfsk-version"])
{
    MfskQ65Abi.VerifyPackagedRuntime();
    Console.WriteLine("PASS: loaded mfsk 0.18.0 ABI 3.");
    return;
}
if (args is ["--q65-reference", var reportPath])
{
    Q65ReferenceComparison.Run(reportPath);
    return;
}
if (args is ["--q65-self-test"])
{
    Q65Command.SelfTest();
    NativeDigitalSelfTest.Run();
    return;
}
if (args is ["--ft4-self-test"])
{
    Ft4Command.SelfTest();
    return;
}
if (args is ["--ft4-encode", var message, var output])
{
    Ft4Command.EncodeFile(message, output);
    return;
}
if (args is ["--ft4-decode", var pcmPath])
{
    Ft4Command.DecodeFile(pcmPath);
    return;
}
var inputName = Environment.GetEnvironmentVariable("SKYROOF_RX_AUDIO_BUS") ?? "skyroof-rx-audio";
var outputName = Environment.GetEnvironmentVariable("SKYROOF_AF_SPECTRUM_BUS") ?? "skyroof-af-spectrum";
var channels = int.TryParse(Environment.GetEnvironmentVariable("SKYROOF_RX_AUDIO_CHANNELS"),
    out var requested) ? requested : 1;
if (channels is < 1 or > 2) throw new ArgumentException("Invalid RX channel count.");

await using var cw = new CwLiveReceiver(channels);
await using var q65 = new Q65LiveReceiver(channels);
await using var telemetry = new TelemetryLiveReceiver(channels);
await using var digital = new NativeDigitalLiveReceiver(channels);
await using var ipc = await DspIpcHost.StartAsync(cw, q65, telemetry, digital);
using var spectrum = new NamedSignalRing(outputName, slots: 64, payloadCapacity: 4096,
    initialEpoch: (ulong)RandomNumberGenerator.GetInt32(1, int.MaxValue));
var analyzer = new AudioSpectrumTransform();
await using var ft4 = new Ft4LiveReceiver(channels);
ulong inputEpoch = 0;
Console.WriteLine($"SkyRoof DSP: input={inputName}, AF spectrum={outputName}, channels={channels}");

while (true)
{
    try
    {
        using var input = new NamedSignalRing(inputName, slots: 64, payloadCapacity: 4096);
        var cursor = new SignalCursor();
        while (true)
        {
            if (!input.TryReadNext(cursor, out var frame) || frame is null)
            {
                await Task.Delay(10);
                continue;
            }
            if (inputEpoch != frame.StreamEpoch)
            {
                inputEpoch = frame.StreamEpoch;
                analyzer.Reset(inputEpoch);
                spectrum.ResetEpoch((ulong)RandomNumberGenerator.GetInt32(1, int.MaxValue));
            }
            ft4.Accept(frame);
            cw.Accept(frame);
            q65.Accept(frame);
            digital.Accept(frame);
            telemetry.Accept(frame);
            var oldDiscontinuities = analyzer.Discontinuities;
            analyzer.Accept(frame, channels, (firstSample, db) =>
                {
                    var payload = new byte[db.Length * sizeof(float)];
                    for (var i = 0; i < db.Length; ++i)
                        BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(i * 4, 4), db[i]);
                    spectrum.Publish(firstSample, frame.MonotonicTimestampTicks, frame.SampleRate,
                        db.Length, payload);
                });
            if (analyzer.Discontinuities != oldDiscontinuities)
                spectrum.ResetEpoch((ulong)RandomNumberGenerator.GetInt32(1, int.MaxValue));
        }
    }
    catch (InvalidDataException)
    {
        // Media may not have created the RX ring yet.
        await Task.Delay(200);
    }
}
