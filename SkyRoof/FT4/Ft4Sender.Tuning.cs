using Serilog;
using VE3NEA;

namespace SkyRoof
{
  public partial class Ft4Sender
  {
    private void TuneThreadProcedure()
    {
      bool pttActive = false;
      try
      {
        int samplesNeeded = 0;
        double sinePhase = 0;
        double phaseInc = 0;

        BeginTransmit(ref pttActive);
        Thread.Sleep(PttOnMargin);

        while (!Stopping)
        {
          Thread.Sleep(50);
          samplesNeeded = Math.Max(0, LeadSampleCount - Soundcard.Buffer.Count);
          if (samplesNeeded <= 0) continue;

          phaseInc = 2.0 * Math.PI * (TxAudioFrequency - XitOffset) / NativeFT4Coder.SAMPLING_RATE;
          for (int i = 0; i < samplesNeeded; i++)
          {
            TxBuffer[i] = (float)Math.Sin(sinePhase);
            sinePhase += phaseInc;
            if (sinePhase > 2 * Math.PI) sinePhase -= 2 * Math.PI;
          }

          Soundcard.AddSamples(TxBuffer, 0, samplesNeeded);
        }

        Soundcard.Buffer.Clear();
        Thread.Sleep(PttOffMargin);
        EndTransmit(ref pttActive);
      }
      catch (Exception ex)
      {
        Log.Error(ex, "FT4 tuning worker failed");
      }
      finally
      {
        try { Soundcard.Buffer.Clear(); }
        catch (Exception ex)
        {
          // Cleanup failure must never skip the following PTT release.
          Log.Warning(ex, "FT4 PCM cleanup failed; forcing transmit release");
        }
        EndTransmitNoThrow(ref pttActive);
      }
    }

  }
}
