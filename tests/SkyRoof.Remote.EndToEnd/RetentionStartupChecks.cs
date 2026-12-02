using Google.Protobuf;
using System.Text;
using SkyRoof.Remote.Ipc;

internal sealed record RetentionStartupChecks(string OldWav, string NewWav, string UnknownWav,
    string Completed, string Active, string Incomplete)
{
    public static RetentionStartupChecks Prepare(string stem)
    {
        string recordings = stem + "-recordings", jobs = stem + "-auto-qso";
        Directory.CreateDirectory(recordings);
        Directory.CreateDirectory(jobs);
        var old = DateTime.UtcNow.AddDays(-60);
        string expired = WriteWav(recordings, old);
        string recent = WriteWav(recordings, DateTime.UtcNow);
        string unknown = Path.Combine(recordings, "manual-archive.wav");
        File.Copy(expired, unknown);
        File.SetLastWriteTimeUtc(unknown, old);
        return new(expired, recent, unknown,
            WriteJob(jobs, old, false, true), WriteJob(jobs, old, true, true),
            WriteJob(jobs, old, false, false));
    }

    private static string WriteWav(string root, DateTime date)
    {
        var path = Path.Combine(root, $"skyroof-{date:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.wav");
        using (var writer = new BinaryWriter(File.Create(path), Encoding.ASCII))
        {
            writer.Write("RIFF"u8);
            writer.Write(516);
            writer.Write("WAVEfmt "u8);
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(48000);
            writer.Write(96000);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write("data"u8);
            writer.Write(480);
            writer.Write(new byte[480]);
        }
        File.SetLastWriteTimeUtc(path, date);
        return path;
    }

    private static string WriteJob(string root, DateTime date, bool running, bool complete)
    {
        string id = Guid.NewGuid().ToString("N"), folder = Path.Combine(root, id);
        Directory.CreateDirectory(folder);
        var state = new AutoQsoStatus { JobId = id, Running = running,
            State = running ? "running" : "completed", LastSequence = 1 };
        WriteOld(Path.Combine(folder, "status.pb"), state.ToByteArray(), date);
        if (complete)
            WriteOld(Path.Combine(folder, "event-00000000000000000001.pb"),
                new AutoQsoEvent { Sequence = 1, State = state.State }.ToByteArray(), date);
        return folder;
    }

    private static void WriteOld(string file, byte[] data, DateTime date)
    {
        File.WriteAllBytes(file, data);
        File.SetLastWriteTimeUtc(file, date);
    }

    public void Verify()
    {
        if (File.Exists(OldWav) || Directory.Exists(Completed))
            throw new InvalidOperationException("Station startup did not expire completed old archives");
        if (!File.Exists(NewWav) || !File.Exists(UnknownWav) || !Directory.Exists(Incomplete))
            throw new InvalidOperationException("Station retention removed recent, unknown or incomplete archives");
        var state = AutoQsoStatus.Parser.ParseFrom(File.ReadAllBytes(Path.Combine(Active, "status.pb")));
        if (state.Running || state.State != "interrupted" || state.LastSequence != 2)
            throw new InvalidOperationException("Previously running job was not recovered before retention");
        // Keep the existing recording-list tests isolated from this fixture.
        File.Delete(NewWav);
        File.Delete(UnknownWav);
        Directory.Delete(Active, true);
        Directory.Delete(Incomplete, true);
        Console.WriteLine("PASS: actual Station startup retention expires completed archives, preserves unknown/recent/incomplete data and recovered jobs.");
    }
}
