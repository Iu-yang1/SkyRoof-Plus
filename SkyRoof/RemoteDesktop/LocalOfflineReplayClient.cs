using Grpc.Core;
using SkyRoof.Remote.Dsp;
using SkyRoof.Remote.Ipc;
using SkyRoof.Remote.Station;
using SkyRoof.Satellites;
using VE3NEA.SkyTlm.Core;

namespace SkyRoof.RemoteDesktop;

/// <summary>Standalone uses the same attempt factory, DSP worker and archive
/// as Station, but opens the operator-selected local recording directly.</summary>
internal sealed class LocalOfflineReplayClient : IOfflineReplayClient, IDisposable
{
    private readonly Context _context;
    private readonly DspReplayJobs _jobs = new();
    private readonly ReplayRecordingStore _store = new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SkyRoof", "Standalone", "telemetry-replay"), Path.GetFullPath);

    internal LocalOfflineReplayClient(Context context) => _context = context;

    public Task<ReplayUploadReceipt> UploadReplayAsync(ReplayUpload request, CancellationToken token) =>
        _store.UploadAsync(request, token);

    public Task<ReplayRecordingInfo> InspectReplayAsync(ReplayInput request, CancellationToken token) =>
        Task.Run(() => _store.Inspect(request), token);

    public Task<ReplayJob> StartReplayAsync(ReplayStart request, CancellationToken token) =>
        Task.Run(() => _jobs.Start(ReplayAttemptFactory.Prepare(_store, request, OrbitBackendRegistry.Capture().Backend)), token);

    public Task<ReplayBatchReply> StartReplaySegmentsAsync(ReplayStart request, CancellationToken token) =>
        StartReplayBatchAsync(ReplaySegmentPlanner.Plan(_store, request), token);

    public Task<ReplayBatchReply> StartReplayBatchAsync(ReplayBatchRequest request, CancellationToken token) =>
        Task.Run(() => ReplayBatchCoordinator.StartPreparedAsync(request,
            item => ReplayAttemptFactory.Prepare(_store, item, OrbitBackendRegistry.Capture().Backend),
            (group, _) => Task.FromResult(_jobs.StartGroup(group)), token), token);

    public async Task<ReplayCompareReply> CompareReplayAsync(ReplayCompareRequest request, CancellationToken token)
    {
        var result = new ReplayCompareReply();
        foreach (string id in request.AttemptIds.Distinct(StringComparer.Ordinal))
        {
            var job = await ReplayStatusAsync(id, token);
            result.Comparisons.Add(await Task.Run(() => ReplayComparisonReader.Read(_store, job, token), token));
        }
        return result;
    }

    public Task<ReplayJob> RecoverAricaAsync(ReplayAricaRecoveryRequest request, CancellationToken token) =>
        Task.Run(() => ReplayAricaRecovery.Recover(_store, request, token), token);

    public Task<ReplayJob> ReplayStatusAsync(string attempt, CancellationToken token) => Task.Run(() => ReadStatus(attempt), token);

    private ReplayJob ReadStatus(string attempt)
    {
        var saved = _store.Status(attempt);
        if (Terminal(saved.State)) return saved;
        try { return _jobs.Get(attempt).Snapshot(); }
        catch (RpcException e) when (e.StatusCode == StatusCode.NotFound)
        {
            saved = _store.Status(attempt);
            if (!Terminal(saved.State))
            {
                saved.State = "Interrupted";
                saved.Detail = "No matching active replay attempt.";
            }
            return saved;
        }
    }

    private static bool Terminal(string state) => state is "Completed" or "Failed" or "Cancelled" or "Interrupted";

    public Task<ReplayJob> ControlReplayAsync(ReplayControl request, CancellationToken token)
    {
        try { return Task.FromResult(_jobs.Get(request.AttemptId).Control(request.Operation)); }
        catch (RpcException e) when (e.StatusCode == StatusCode.NotFound)
        { return ReplayStatusAsync(request.AttemptId, token); }
    }

    public Task<ReplayPage> ReplayResultsAsync(ReplayPageRequest request, CancellationToken token) =>
        Task.Run(() => _store.Results(request), token);

    public Task<ReplayJobList> ListReplayJobsAsync(CancellationToken token) =>
        Task.Run(_store.List, token);

    public Task<ReplaySpectrumReply> ReplaySpectrumAsync(ReplayViewport request, CancellationToken token) =>
        Task.Run(() =>
        {
            var paths = _store.ResolveSources(request.Input);
            var viewport = new DspReplayViewport { Viewport = request, SourcePath = paths[0] };
            viewport.SourcePaths.AddRange(paths);
            return DspTelemetryReplayService.Scan(viewport, token);
        }, token);

    public async Task CopyReplayArtifactAsync(ReplayArtifactRequest request, Stream output, CancellationToken token)
    {
        using var input = new FileStream(_store.ArtifactPath(request), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        await input.CopyToAsync(output, token);
    }

    public Task<StationRecordingListResult> ListStationRecordingsAsync(string cursor, CancellationToken token) =>
        Task.FromResult(new StationRecordingListResult());

    public Task<CatalogSearchResult> SearchCatalogAsync(string query, CancellationToken token)
    {
        if (query.Equals("@telemetry", StringComparison.OrdinalIgnoreCase)) query = "";
        else if (query.StartsWith("@telemetry:", StringComparison.OrdinalIgnoreCase)) query = query[11..];
        var result = new CatalogSearchResult();
        foreach (var satellite in _context.SatnogsDb.Satellites
            .Where(s => s.norad_cat_id is > 0 && ((s.name ?? "").Contains(query, StringComparison.OrdinalIgnoreCase) ||
                s.norad_cat_id.ToString() == query)).OrderBy(s => s.name))
        {
            var entry = new CatalogSatellite { SatelliteId = satellite.sat_id, Name = satellite.name ?? "", Norad = satellite.norad_cat_id ?? 0 };
            foreach (var transmitter in satellite.Transmitters)
            {
                token.ThrowIfCancellationRequested();
                var p = SignalParamsResolver.Resolve(transmitter);
                if (p is null || !SignalParamsResolver.IsTelemetryDecodable(p)) continue;
                entry.Transmitters.Add(new CatalogTransmitter
                {
                    Id = transmitter.uuid, Description = transmitter.description ?? "",
                    Link = new RadioLinkProfile { DownlinkLowHz = transmitter.downlink_low ?? 0 },
                    Telemetry = new CatalogTelemetryProfile
                    {
                        Source = "Local SatNOGS resolver", Modulation = p.Modulation.ToString(), Framing = p.Framing.ToString(),
                        Baud = p.Baud, DeviationHz = p.Deviation ?? 0,
                        DifferentialMode = Switch(p.Differential, "differential", "coherent"),
                        Manchester = p.Manchester == true, AfCarrierHz = p.AfCarrier ?? 0,
                        Convolutional = p.Convolutional ?? "", FrameSize = p.FrameSize ?? 0,
                        RsInterleaving = p.RsInterleaving ?? 0, RsBasis = p.RsBasis ?? "",
                        RsMode = Switch(p.RsEnabled, "on", "off"), ScramblerMode = Switch(p.Scrambler, "on", "off"),
                        DecoderProtocol = p.Framing == Framing.HADES && SignalParamsResolver.IsUnne1bDownlink(transmitter, satellite) ? "unne1b" : ""
                    }
                });
            }
            if (entry.Transmitters.Count > 0) result.Satellites.Add(entry);
        }
        string directory = Path.Combine(VE3NEA.Utils.GetUserDataFolder(), "Downloads", "satyaml");
        var yaml = SatyamlDb.Load(directory);
        if (yaml is not null)
        {
            var entries = result.Satellites.ToList();
            var imported = SatyamlReplayProfiles.Build(yaml).Where(s =>
                s.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || s.Norad.ToString() == query);
            SatyamlReplayProfiles.Merge(entries, imported);
            result.Satellites.Clear();
            result.Satellites.AddRange(entries.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase));
        }
        return Task.FromResult(result);
    }

    private static string Switch(bool? value, string yes, string no) => value == true ? yes : value == false ? no : "auto";

    public void Dispose() => _jobs.Dispose();
}
