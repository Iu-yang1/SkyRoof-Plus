using Serilog;
using VE3NEA;

namespace SkyRoof
{
  internal static class Program
  {
    // SystemAware remains the stable/Wine-compatible default. Windows
    // operators can test true multi-monitor behavior without rebuilding.
    internal static HighDpiMode SelectDpiMode(string[] arguments, string? preference)
    {
      bool perMonitor = arguments.Contains("--per-monitor-dpi",
          StringComparer.OrdinalIgnoreCase) ||
        string.Equals(preference, "PerMonitorV2",
          StringComparison.OrdinalIgnoreCase);
      bool system = arguments.Contains("--system-dpi",
          StringComparer.OrdinalIgnoreCase) ||
        string.Equals(preference, "SystemAware",
          StringComparison.OrdinalIgnoreCase);
      return perMonitor && !system ? HighDpiMode.PerMonitorV2 :
        HighDpiMode.SystemAware;
    }

    [STAThread]
    static void Main(string[] args)
    {
      if(args.Length>0 && args[0]=="--skycat-worker")
      {
        SkyCatSubprocess.Run(args);
        return;
      }
      if(args.Length>0 && args[0]=="--rotator-engine-worker")
      {
        RotatorEngineSubprocess.RunChild(args);
        return;
      }
      if(args.Length>0 && args[0]=="--rotator-transport-worker")
      {
        SkyRoof.NativeRotator.IsolatedRotatorTransport.RunChild(args);
        return;
      }
      if(args is ["--remote-station", var stationPipe])
      {
        try
        {
          ExceptionLogger.Initialize();
          Application.SetHighDpiMode(SelectDpiMode(args, Environment.GetEnvironmentVariable("SKYROOF_DPI_MODE")));
          Theme.Initialize();
          ApplicationConfiguration.Initialize();
          Application.Run(new RemoteDesktop.StationIpcForm(stationPipe));
        }
        finally { Log.CloseAndFlush(); }
        return;
      }
      using (new SingleInstanceEnforcer())
      {
        try
        {
          ExceptionLogger.Initialize();
          Application.SetHighDpiMode(SelectDpiMode(
            args, Environment.GetEnvironmentVariable("SKYROOF_DPI_MODE")));
          Theme.Initialize(); // must run before any window is created
          ApplicationConfiguration.Initialize();
          RemoteDesktop.DesktopStationSettings profile;
          try { profile = RemoteDesktop.DesktopStationSettings.Load(); }
          catch (Exception error)
          {
            using var recovery = new RemoteDesktop.DesktopStationSettingsDialog(false, error.Message);
            recovery.ShowDialog();
            return;
          }
          if (args is ["--remote-settings"])
          {
            using var settings = new RemoteDesktop.DesktopStationSettingsDialog(true);
            settings.ShowDialog();
            return;
          }
          if (profile.Mode == RemoteDesktop.DesktopStationMode.ServerWorkspace)
            Application.Run(new RemoteDesktop.StationIpcForm(profile.StationPipe, profile.EffectiveWebOrigin));
          else if (profile.Mode == RemoteDesktop.DesktopStationMode.RemoteClient)
            RemoteDesktop.RemoteStationLogin.Run(profile);
          else
            Application.Run(new MainForm());
        }
        finally
        {
          Log.Information("Stopping SkyRoof\r\n\r\n-----------------------\r\n");
          Log.CloseAndFlush();
        }
      }
    }
  }
}