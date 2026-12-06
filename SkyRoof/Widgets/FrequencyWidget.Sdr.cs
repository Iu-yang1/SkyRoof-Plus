using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Diagnostics;
using System.DirectoryServices;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using VE3NEA;
using SkyRoof.AFC;

namespace SkyRoof
{
  public partial class FrequencyWidget
  {
    private double AfcSlicerRate()
    {
      double rate = RadioLink.IsTerrestrial ? 0 : RadioLink.DownlinkDopplerRate;
      var snapshot = AfcController.Snapshot;
      if (ctx.Settings.Afc.Enabled && snapshot.Control == AfcControlMode.Auto &&
          snapshot.State == AfcLockState.Locked && !IsAfcTransmitting && !CwEchoMeasuring &&
          double.IsFinite(snapshot.ResidualRateHzPerSecond))
        rate += snapshot.ResidualRateHzPerSecond;
      return rate;
    }

    private void SetSlicerFrequency()
    {
      if (ctx.Sdr?.Enabled != true) return;

      double bandwidth = ctx.Sdr.Info.MaxBandwidth;
      double low = ctx.Sdr.Frequency - bandwidth / 2;
      double high = ctx.Sdr.Frequency + bandwidth / 2;

      double targetFrequency = RadioLink.CorrectedDownlinkFrequency + AfcRxOffset;

      if (targetFrequency < low || targetFrequency > high)
        if (ctx.Sdr.IsFrequencySupported(targetFrequency))
        {
          BringToPassband(targetFrequency);
          ctx.WaterfallPanel?.SetCenterFrequency(ctx.Sdr.Info.Frequency);
        }
        else
          return;

      low = ctx.Sdr.Frequency - bandwidth / 2;
      high = ctx.Sdr.Frequency + bandwidth / 2;

      if (targetFrequency >= low && targetFrequency <= high)
        if (ctx.Slicer?.Enabled == true)
        {
          // terrestrial has no doppler ramp; otherwise extrapolate at the last estimated rate
          double rate = AfcSlicerRate();
          ctx.Slicer.SetOffset(targetFrequency - ctx.Sdr.Frequency, rate, ctx.Sdr.Frequency);
        }
    }

    private bool BringToPassband(double frequency)
    {
      double bandWing = SdrConst.MAX_BANDWIDTH / 2;
      if (ctx.Sdr is not { } sdr) return false;
      double sdrWing = sdr.Info.MaxBandwidth / 2;

      bool uhf = frequency >= SdrConst.UHF_CENTER_FREQUENCY - bandWing &&
        frequency <= SdrConst.UHF_CENTER_FREQUENCY + bandWing;

      if (uhf)
      {
        double minCenter = SdrConst.UHF_CENTER_FREQUENCY - bandWing + sdrWing;
        double maxCenter = SdrConst.UHF_CENTER_FREQUENCY + bandWing - sdrWing;
        frequency = Math.Max(minCenter, Math.Min(maxCenter, frequency));
      }

      bool vhf = frequency >= SdrConst.VHF_CENTER_FREQUENCY - bandWing &&
        frequency <= SdrConst.VHF_CENTER_FREQUENCY + bandWing;

      if (vhf)
      {
        double minCenter = SdrConst.VHF_CENTER_FREQUENCY - bandWing + sdrWing;
        double maxCenter = SdrConst.VHF_CENTER_FREQUENCY + bandWing - sdrWing;
        frequency = Math.Max(minCenter, Math.Min(maxCenter, frequency));
      }

      if (ctx.Sdr.IsFrequencySupported(frequency))
      {
        ctx.Sdr.Frequency = frequency;
        return true;
      }
      else return false;
    }
    //                                       transverter
    // Slicer tuning when a transverter feeds the SDR: the SDR is tuned to the IF, which is the
    // RF minus the LO offset of the transverter band. When no band covers the RF, no offset
    // applies and the no-transverter code does the tuning.
    private void XverterSetSlicerFrequency()
    {
      if (ctx.Sdr?.Enabled != true) return;

      double rfFrequency = RadioLink.CorrectedDownlinkFrequency + AfcRxOffset;
      var band = ctx.Settings.Transverter.GetSdrBand(rfFrequency);

      if (band == null)
      {
        XverterBand = null;
        SetSlicerFrequency();
        return;
      }

      var prevBand = XverterBand;
      XverterBand = band;

      double bandwidth = ctx.Sdr.Info.MaxBandwidth;
      double ifFrequency = rfFrequency - band.LoOffset;
      double bandIfLow = band.RfLow - band.LoOffset;
      double bandIfHigh = band.RfHigh - band.LoOffset;

      // on first activation or band crossing, retune the SDR to the IF center of the new band
      // so that the entire IF band is in view (when bandwidth allows)
      if (band != prevBand)
      {
        double ifCenter = (bandIfLow + bandIfHigh) / 2;
        if (ctx.Sdr.IsFrequencySupported(ifCenter))
        {
          ctx.Sdr.Frequency = ifCenter;
          ctx.WaterfallPanel?.SetCenterFrequency(GetSdrRfCenter());
        }
      }

      double low = ctx.Sdr.Frequency - bandwidth / 2;
      double high = ctx.Sdr.Frequency + bandwidth / 2;

      if (ifFrequency < low || ifFrequency > high)
        if (ctx.Sdr.IsFrequencySupported(ifFrequency))
        {
          XverterBringToPassband(ifFrequency, band);
          ctx.WaterfallPanel?.SetCenterFrequency(GetSdrRfCenter());
        }
        else
          return;

      low = ctx.Sdr.Frequency - bandwidth / 2;
      high = ctx.Sdr.Frequency + bandwidth / 2;

      if (ifFrequency >= low && ifFrequency <= high)
        if (ctx.Slicer?.Enabled == true)
        {
          // terrestrial has no doppler ramp; otherwise extrapolate at the last estimated rate
          double rate = AfcSlicerRate();
          ctx.Slicer.SetOffset(ifFrequency - ctx.Sdr.Frequency, rate, ctx.Sdr.Frequency+band.LoOffset);
        }
    }

    private bool XverterBringToPassband(double ifFrequency, TransverterBand band)
    {
      if (ctx.Sdr is not { } sdr) return false;
      double sdrWing = sdr.Info.MaxBandwidth / 2;
      double bandIfLow = band.RfLow - band.LoOffset;
      double bandIfHigh = band.RfHigh - band.LoOffset;

      // constrain the new SDR center so that the passband stays within the transverter band
      if (bandIfHigh - bandIfLow >= 2 * sdrWing)
      {
        double minCenter = bandIfLow + sdrWing;
        double maxCenter = bandIfHigh - sdrWing;
        ifFrequency = Math.Max(minCenter, Math.Min(maxCenter, ifFrequency));
      }

      if (ctx.Sdr.IsFrequencySupported(ifFrequency))
      {
        ctx.Sdr.Frequency = ifFrequency;
        return true;
      }
      else return false;
    }

    // Returns the RF center frequency of the SDR.
    // When the transverter is active on a band, adds the LO offset back to the SDR's IF center
    // so callers see the displayed RF (e.g., for waterfall scale and ham-band detection).
    public double GetSdrRfCenter()
    {
      if (ctx?.Sdr == null) return 0;

      var xverter = ctx.Settings.Transverter;
      if (!xverter.SdrOffsetEnabled) return ctx.Sdr.Info.Frequency;

      var band = xverter.GetSdrBand(RadioLink.CorrectedDownlinkFrequency);
      return ctx.Sdr.Info.Frequency + (band?.LoOffset ?? 0);
    }
    //                                settings to/from UI
  }
}
