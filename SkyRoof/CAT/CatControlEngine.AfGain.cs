using System.Globalization;
using Serilog;

namespace SkyRoof
{
  public partial class CatControlEngine
  {
    private int requestedIcomAfGain = -1;
    private int pendingIcomAfGainRead;
    internal bool SupportsIcomAfGain => SupportsIcomScopeOutput && IsIc705ScopeModel;
    internal event Action<int?>? IcomAfGainReadbackReceived;

    internal bool RequestIcomAfGainReadback()
    {
      if (!SupportsIcomAfGain) return false;
      Interlocked.Exchange(ref pendingIcomAfGainRead, 1);
      return true;
    }

    internal bool RequestIcomAfGainWrite(int value)
    {
      if (!SupportsIcomAfGain || value is < 0 or > 255) return false;
      Interlocked.Exchange(ref requestedIcomAfGain, value);
      return true;
    }

    private void ProcessIcomAfGain()
    {
      int requested = Interlocked.Exchange(ref requestedIcomAfGain, -1);
      bool read = Interlocked.Exchange(ref pendingIcomAfGainRead, 0) != 0;
      if (!SupportsIcomAfGain || (requested < 0 && !read)) return;
      if (requested >= 0)
        TryWriteIcomAfGain(requested);
      string? reply = SendReadCommand("U AF_GAIN_READ");
      int? confirmed = int.TryParse(reply, NumberStyles.None, CultureInfo.InvariantCulture, out int raw)
        && raw is >= 0 and <= 255 ? raw : null;
      syncContext.Post(_ => IcomAfGainReadbackReceived?.Invoke(confirmed), null);
    }

    private void TryWriteIcomAfGain(int raw)
    {
      if (!SendWriteCommand("U AF_GAIN " + raw.ToString(CultureInfo.InvariantCulture)))
        Log.Warning("IC-705 hardware AF gain write was not confirmed");
    }
  }
}
