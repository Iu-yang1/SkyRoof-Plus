using Google.Protobuf;
using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

internal sealed class StationTargetGroupStore
{
    private readonly object gate = new();
    private readonly string path = ResolvePath();

    private static string ResolvePath()
    {
        var explicitPath = Environment.GetEnvironmentVariable("SKYROOF_TARGET_GROUP_FILE");
        if (!string.IsNullOrWhiteSpace(explicitPath)) return Path.GetFullPath(explicitPath);
        // Existing station configurations already isolate their tracking state.
        var trackingPath = Environment.GetEnvironmentVariable("SKYROOF_TRACKING_JOB_FILE");
        if (!string.IsNullOrWhiteSpace(trackingPath))
            return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(trackingPath)) ?? throw new InvalidDataException("Tracking job path must have a parent."), "target-groups.pb");
        return Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SkyRoof", "Remote",
            "groups-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
                Environment.GetEnvironmentVariable("SKYROOF_STATION_PIPE") ?? "skyroof-station-core")))[..16] + ".pb"));
    }

    private StationTargetGroups Read() => File.Exists(path) ? StationTargetGroups.Parser.ParseFrom(File.ReadAllBytes(path)) : new();

    internal StationTargetGroups List()
    {
        lock (gate) return Read();
    }

    internal StationTargetGroups Save(StationGroupMutation mutation)
    {
        lock (gate)
        {
            var state = Read();
            if (state.Revision != mutation.ExpectedRevision)
                throw new RpcException(new Status(StatusCode.FailedPrecondition, "Groups changed; reload before editing."));
            var group = mutation.Group;
            if (group is null || !Guid.TryParseExact(group.Id, "N", out _))
                throw new RpcException(new Status(StatusCode.InvalidArgument, "Group ID is required."));
            int index = state.Groups.ToList().FindIndex(g => g.Id == group.Id);
            if (mutation.Delete)
            {
                if (index >= 0) state.Groups.RemoveAt(index);
            }
            else
            {
                Validate(group);
                if (index >= 0) state.Groups[index] = group.Clone();
                else state.Groups.Add(group.Clone());
            }
            state.Revision++;
            Write(state);
            return state;
        }
    }

    private static void Validate(StationTargetGroup group)
    {
        if (string.IsNullOrWhiteSpace(group.Name) || group.Targets.Select(t => t.Id).Distinct().Count() != group.Targets.Count ||
            group.Targets.Any(t => !Guid.TryParseExact(t.Id, "N", out _) || string.IsNullOrWhiteSpace(t.Label) || t.Tracking is null ||
                (t.RecordAudio && t.RecordIq) || !double.IsFinite(t.MinimumPeakDegrees) || t.MinimumPeakDegrees is < 0 or > 90))
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid target group or target preset."));
    }

    private void Write(StationTargetGroups groups)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new InvalidDataException("Group path must have a parent."));
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            { groups.WriteTo(stream); stream.Flush(true); }
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
