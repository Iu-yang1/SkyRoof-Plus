using SkyRoof.Remote.Ipc;
using SkyRoof.RemoteDesktop;
using SkyRoof.Remote.SignalBus;

internal static class StationRecordingRestartChecks
{
    internal static async Task<string> BeginAsync(string pipe, string bus)
    {
        using var client = new StationIpcClient(pipe);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var state = await client.StartStationRecordingAsync(StationSignalKind.StationSignalRxAudio, timeout.Token, true);
        if (!state.Running || !state.ResumeAfterRestart) throw new InvalidDataException("Recording intent not armed.");
        using var ring = new NamedSignalRing(bus, 64, 4096, 70);
        for (int i = 0; i < 100 && state.Samples < 9600; i++)
        {
            ring.Publish((ulong)(i * 960), System.Diagnostics.Stopwatch.GetTimestamp(), 48000, 960, new byte[1920]);
            await Task.Delay(50, timeout.Token);
            state = await client.StationRecordingAsync(timeout.Token);
        }
        if (state.Samples < 9600 || state.Files.Count == 0) throw new InvalidDataException("No persisted sample window recorded before process kill.");
        return state.Id;
    }

    internal static async Task VerifyAsync(string pipe, string bus, string directory, string id)
    {
        using var client = new StationIpcClient(pipe);
        using var ring = new NamedSignalRing(bus, 64, 4096, 71);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        var state = await client.StationRecordingAsync(token);
        if (!state.Running || !state.ResumeAfterRestart || state.Id != id)
            throw new InvalidDataException("Station recorder did not restore the durable task ID.");
        if (state.Samples <= 0 || state.Files.Count == 0)
            throw new InvalidDataException("Previous recording segment or statistics were not recovered.");
        long before = state.Samples;
        int files = state.Files.Count;
        var pcm = new byte[1920];
        for (int i = 0; i < 100 && state.Samples <= before; i++)
        {
            ring.Publish((ulong)(i * 960), System.Diagnostics.Stopwatch.GetTimestamp(), 48000, 960, pcm);
            await Task.Delay(50, token);
            state = await client.StationRecordingAsync(token);
        }
        var stale = await client.StopStationRecordingAsync(token, "old-job");
        if (!stale.Running || stale.Id != id) throw new InvalidDataException("Stale recording STOP canceled current job.");
        var stopped = await client.StopStationRecordingAsync(token, id);
        if (stopped.Running || stopped.ResumeAfterRestart || stopped.Samples <= before || stopped.Files.Count <= files ||
            File.Exists(Path.Combine(directory, "recording-job.json")))
            throw new InvalidDataException("Restored recording did not capture or clear the durable intent on Stop.");
        var list = await client.ListStationRecordingsAsync("", token);
        if (stopped.Files.Any(name => !list.Files.Any(file => file.Name == name && file.Finalized)))
            throw new InvalidDataException("Recovered WAV not finalized.");
        Console.WriteLine("PASS: Station recording intent survives real process termination, resumes and clears on explicit Stop.");
    }
}
