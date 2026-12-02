using System.Globalization;
using System.Text;
using Google.Protobuf;
using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

public sealed partial class StationLogbookService : StationLogbook.StationLogbookBase
{
    private readonly object gate = new();
    private readonly string directory = Environment.GetEnvironmentVariable("SKYROOF_LOGBOOK_DIRECTORY") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SkyRoofRemote", "logbook");

    private StationLogbookStore? store;
    private StationLogbookStore Store => store ??= new StationLogbookStore(directory);

    public override Task<QsoMutationResult> Mutate(QsoMutationRequest request, ServerCallContext context)
    {
        if (request.Expected is null || (!request.Delete && request.Replacement is null) ||
            (request.Delete && request.Replacement is not null))
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Expected QSO and either replacement or delete required."));
        var expected = Normalize(request.Expected);
        var replacement = request.Delete ? null : Normalize(request.Replacement);
        if (replacement is not null && replacement.Id != expected.Id)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "QSO ID cannot change."));
        lock (gate) return Task.FromResult(Store.Mutate(expected, replacement));
    }

    public override Task<QsoRecord> Save(QsoRecord request, ServerCallContext context)
    {
        var qso = Normalize(request);
        lock (gate) return Task.FromResult(Store.Save(qso));
    }

    public override Task<QsoImportResult> ImportAdif(QsoImportRequest request, ServerCallContext context)
    {
        try
        {
            var records = StationAdif.Parse(request.Content, request.FallbackStationCall).Select(Normalize).ToArray();
            lock (gate) Store.Import(records, context.CancellationToken);
            return Task.FromResult(new QsoImportResult { Count = records.Length });
        }
        catch (InvalidDataException error)
        { throw new RpcException(new Status(StatusCode.InvalidArgument, error.Message)); }
    }

    public override Task<QsoSyncResult> Sync(QsoSyncRequest request, ServerCallContext context)
    {
        lock (gate) return Task.FromResult(Store.Sync(request));
    }

    public override Task<QsoSearchResult> Search(QsoSearch request, ServerCallContext context)
    {
        lock (gate)
        {
            var list = ReadPage(request, context.CancellationToken);
            var result = new QsoSearchResult();
            result.Records.AddRange(list.Take(PageSize(request)));
            if (list.Count > result.Records.Count)
                result.NextBeforeId = result.Records[^1].Id;
            return Task.FromResult(result);
        }
    }

    public override Task<QsoAdif> Export(QsoSearch request, ServerCallContext context)
    {
        lock (gate)
        {
            var page = ReadPage(request, context.CancellationToken);
            var records = page.Take(PageSize(request)).ToArray();
            var content = new StringBuilder("SkyRoof Remote ADIF export\n<PROGRAMID:14>SkyRoof Remote<EOH>\n");
            foreach (var record in records) content.Append(FormatAdif(record));
            return Task.FromResult(new QsoAdif { Content = content.ToString(), Count = records.Length,
                NextBeforeId = page.Count > records.Length ? records[^1].Id : "" });
        }
    }

    private static int PageSize(QsoSearch query) => Math.Clamp(query.Limit == 0 ? 100 : query.Limit, 1, 1000);

    private List<QsoRecord> ReadPage(QsoSearch query, CancellationToken ct) =>
        Store.Search(query, PageSize(query), ct);

    internal static QsoRecord Normalize(QsoRecord request)
    {
        var qso = request.Clone();
        if (!Guid.TryParseExact(qso.Id, "N", out _))
            throw new RpcException(new Status(StatusCode.InvalidArgument, "QSO requires a client-generated GUID in N format."));
        qso.Id = qso.Id.ToLowerInvariant();
        qso.Call = qso.Call.Trim().ToUpperInvariant();
        qso.StationCall = qso.StationCall.Trim().ToUpperInvariant();
        qso.Mode = qso.Mode.Trim().ToUpperInvariant();
        qso.Submode = qso.Submode.Trim().ToUpperInvariant();
        qso.Grid = qso.Grid.Trim().ToUpperInvariant();
        qso.MyGrid = qso.MyGrid.Trim().ToUpperInvariant();
        qso.Band = qso.Band.Trim().ToLowerInvariant();
        qso.Propagation = qso.Propagation.Trim().ToUpperInvariant();
        qso.Satellite = qso.Satellite.Trim().ToUpperInvariant();
        if (!ValidCall(qso.Call) || !ValidCall(qso.StationCall) || qso.Mode.Length == 0 ||
            qso.Band.Length == 0 || qso.TxHz < 0 || qso.RxHz < 0 ||
            qso.UtcMilliseconds <= 0 || qso.UtcMilliseconds > 253402300799999 ||
            (qso.Propagation == "SAT" && qso.Satellite.Length == 0))
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Call, station call, UTC, band and mode required; SAT requires satellite."));
        try { AdifExtensionFields.Normalize(qso); }
        catch (InvalidDataException error) { throw new RpcException(new Status(StatusCode.InvalidArgument, error.Message)); }
        if (qso.ToByteArray().Length > 32768)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "QSO record exceeds 32 KiB."));
        return qso;
    }

    private static bool ValidCall(string call) => call.Length is >= 3 and <= 32 &&
        call.Any(char.IsAsciiDigit) && call.All(c => char.IsAsciiLetterOrDigit(c) || c == '/');
}
