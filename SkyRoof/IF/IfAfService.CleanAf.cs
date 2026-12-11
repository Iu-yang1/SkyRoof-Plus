using System;
using Serilog;
using VE3NEA;

namespace SkyRoof.IF
{
  public sealed partial class IfAfService
  {
    /// <summary>48-kHz post-demodulation AF before voice-only enhancement
    /// and output leveling. Subscribers copy pooled data synchronously.</summary>
    public event EventHandler<DataEventArgs<float>>? CleanDemodulatedAfAvailable;

    // Stateful consumers must observe the same boundary as the IF demodulator:
    // packet loss, queue overflow, source restart and operating mode changes.
    internal event Action<DataEventArgs<float>, bool>? CleanDemodulatedAfFrameAvailable;
    private bool HasCleanAfSubscribers => CleanDemodulatedAfAvailable != null ||
      CleanDemodulatedAfFrameAvailable != null;

    private void PublishCleanAf(float[] samples, int count, DateTime utc, bool discontinuity)
    {
      var frame = new DataEventArgs<float> { Data = samples, Count = count, Utc = utc };
      try { CleanDemodulatedAfFrameAvailable?.Invoke(frame, discontinuity); }
      catch (Exception ex) { Log.Warning(ex, "IF-AF clean PCM frame subscriber failed"); }
      try { CleanDemodulatedAfAvailable?.Invoke(this, frame); }
      catch (Exception ex) { Log.Warning(ex, "IF-AF clean PCM subscriber failed"); }
    }
  }
}
