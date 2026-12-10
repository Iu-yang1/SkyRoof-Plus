using System.Runtime.InteropServices;
using Serilog;
using VE3NEA;

namespace SkyRoof
{
  public class QsoInfo
  {
    public string StationCallsign { get; set; } = string.Empty;
    public string MyGridSquare{ get; set; } = string.Empty;
    public DateTime Utc { get; set; } = DateTime.UtcNow;
    public string Call { get; set; } = string.Empty;
    public string Band { get; set; } = string.Empty;
    public string Mode { get; set; } = string.Empty;
    public string Submode { get; set; } = string.Empty;
    public string PropagationMode { get; set; } = string.Empty;
    public string Q65Mode { get; set; } = string.Empty;
    public DateTime? EndUtc { get; set; }
    public long? FrequencyHz { get; set; }

    public string Sat { get; set; } = string.Empty;
    public string Grid { get; set; }= string.Empty;
    public string State { get; set; } = string.Empty;
    public string Sent { get; set; }= string.Empty;
    public string Recv { get; set; }= string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    

    public string StatusString { get; set; } = string.Empty;
    public string BackColor { get; set; } = "#FFFFFF";
    public string ForeColor { get; set; } = "#000000";
    
    internal ulong TxFreq;

    internal AdifEntry ToAdifEntry()
    {
      AdifEntry entry = new() {
        ["STATION_CALLSIGN"] = StationCallsign,
        ["MY_GRIDSQUARE"] = MyGridSquare,
        ["QSO_DATE"] = Utc.ToString("yyyyMMdd"),
        ["TIME_ON"] = Utc.ToString("HHmmss"),
        ["CALL"] = Call,
        ["BAND"] = Band,
        ["MODE"] = Mode,
      };

      if (Mode == "MFSK") entry["SUBMODE"] = Submode.Length == 0 ? "FT4" : Submode;
      if (FrequencyHz is > 0) entry["FREQ"] = (FrequencyHz.Value / 1_000_000m).ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
      if (EndUtc is { } end) { entry["QSO_DATE_OFF"] = end.ToString("yyyyMMdd"); entry["TIME_OFF"] = end.ToString("HHmmss"); }
      if (PropagationMode.Length != 0) entry["PROP_MODE"] = PropagationMode;
      if (Q65Mode.Length != 0) entry["APP_SKYROOF_Q65_SUBMODE"] = Q65Mode;
      if (Grid != "") entry["GRIDSQUARE"] = Grid;
      if (State != "") entry["STATE"] = State;
      if (Sent != "") entry["RST_SENT"] = Sent;
      if (Recv != "") entry["RST_RCVD"] = Recv;
      if (Name != "") entry["NAME"] = Name;
      if (Notes != "") entry["COMMENT"] = Notes;
      if (Sat != "") entry["SAT_NAME"] = Sat;
      if (Sat != "") entry["PROP_MODE"] = "SAT";

      return entry;
    }
  }

  public static class LoggerInterfaceDll
  {
    public const string DllName = "LoggerInterface.dll";

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Init();

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern string SaveQso(string json);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern string Augment(string json);
    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern string GetStatus(string json);
  }

  public class LoggerInterface
  {
    private bool DllAvailable;
    private AdifLogger? AdifLogger;
    private readonly StationRuntimeState ctx;
    private readonly Action<string> rememberQso;
    private readonly Action<string> showError;
    private readonly Action<Action> post;
    private readonly Func<SatnogsDbSatellite?> selectedSatellite;
    private readonly Action<SatnogsDbSatellite> reportAmsat;

    internal LoggerInterface(StationRuntimeState ctx, Action<string> rememberQso, Action<string> showError,
      Action<Action> post, Func<SatnogsDbSatellite?> selectedSatellite, Action<SatnogsDbSatellite> reportAmsat)
    {
      this.ctx = ctx;
      this.rememberQso = rememberQso;
      this.showError = showError;
      this.post = post;
      this.selectedSatellite = selectedSatellite;
      this.reportAmsat = reportAmsat;

      try
      {
        LoggerInterfaceDll.Init();
        DllAvailable = true;
        Log.Information("LoggerInterface DLL loaded successfully.");
      }
      catch (Exception ex)
      {
        Log.Warning(ex, "Unable to load LoggerInterface.dll. Using AdifLogger.");
        DllAvailable = false;
        AdifLogger = new(ctx.Settings.QsoEntry.NewFileEvery);
      }
    }

    public void SaveQso(QsoInfo qso)
    {
      string json = System.Text.Json.JsonSerializer.Serialize(qso);
      Log.Information($"Saving QSO: {json}");

      // Legacy logger DLL has no verified contract for Q65 metadata. Use the existing managed ADIF log.
      string result = DllAvailable && qso.Submode != "Q65" ? SaveQsoUsingDll(json) : SaveQsoToAdif(qso);

      if (string.IsNullOrEmpty(result))
      {
        Log.Information("QSO Saved.");
        rememberQso(qso.Call);
      }
      else
        showError(result);

        if (qso.Submode != "Q65") post(() => CheckSendAmsatStatus(qso.Utc));
    }

    public QsoInfo Augment(QsoInfo qso)
    {
      if (string.IsNullOrEmpty(qso.Call) || qso.Call.Trim().Length < 3) return qso;

      string json = System.Text.Json.JsonSerializer.Serialize(qso);

      try
      {
        if (DllAvailable)
        {
          json = LoggerInterfaceDll.Augment(json);
          return System.Text.Json.JsonSerializer.Deserialize<QsoInfo>(json)!;
        }
        else
          return AdifLogger!.Augment(qso);
      }
      catch (Exception ex)
      {
        Log.Error(ex, $"Error augmenting QSO {json}.");
        return qso;
      }
    }
    public QsoInfo GetStatus(QsoInfo qso)
    {
      if (string.IsNullOrEmpty(qso.Call) || qso.Call.Trim().Length < 3) return qso;

      string json = System.Text.Json.JsonSerializer.Serialize(qso);

      try
      {
        if (DllAvailable)
        {
          json = LoggerInterfaceDll.GetStatus(json);
          return System.Text.Json.JsonSerializer.Deserialize<QsoInfo>(json)!;
        }
        else
          return AdifLogger!.GetStatus(qso);
      }
      catch (Exception ex)
      {
        Log.Error(ex, $"Error getting QSO status {json}.");
        return qso;
      }
    }

    private string SaveQsoUsingDll(string json)
    {
      try
      {
        return LoggerInterfaceDll.SaveQso(json);
      }
      catch (Exception ex)
      {
        return ex.Message;
      }
    }

    private string SaveQsoToAdif(QsoInfo qso)
    {
      try
      {
        (AdifLogger ??= new(ctx.Settings.QsoEntry.NewFileEvery)).SaveQso(qso);
        return string.Empty;
      }
      catch (Exception ex)
      {
        return ex.Message;
      }
    }

    (string satName, int orbit) LastSentInfo = ("", 0);
    private void CheckSendAmsatStatus(DateTime utc)
    {
      // do not post old qso
      var minutesAgo = (DateTime.UtcNow - utc).TotalMinutes;
      if (minutesAgo < 0 || minutesAgo > 30) return;

      // get info
      var sat = selectedSatellite();
      if (sat == null || sat.AmsatEntries.Count == 0) return;

      // a qso is usually entered in the last seconds of the pass or just after LOS, so the pass that just
      // ended still counts as the pass this qso was made on. only a pass that has not started yet is not
      var pass = ctx.HamPasses.GetCurrentOrNextPass(sat, SatellitePasses.LosGracePeriod);
      if (pass == null || pass.StartTime > DateTime.UtcNow) return;

      // ask only once
      var info = (sat.AmsatEntries[0], pass.OrbitNumber);
      if (info != LastSentInfo) reportAmsat(sat);
      LastSentInfo = info;
    }
  }
}
