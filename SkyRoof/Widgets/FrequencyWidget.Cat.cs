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
    public void SettingsToRadioLink(bool isTerrestrial, double? frequency = null)
    {
      InvalidateAfcTarget("Frequency model changed");
      RadioLink.IsTerrestrial = isTerrestrial;
      if (isTerrestrial) RadioLink.DownlinkFrequency = frequency ?? throw new ArgumentException("Terrestrial RF frequency required",nameof(frequency));

      RadioLink.RitEnabled = false;
      RadioLink.RitOffset = 0;

      if (!isTerrestrial)
      {
        SatnogsDbTransmitter? selectedTx =
          ctx.SatelliteSelector.SelectedTransmitter;
        if (selectedTx == null)
          return;

        RadioLink.Sat = ctx.SatelliteSelector.SelectedSatellite;
        RadioLink.Tx = selectedTx;
        RadioLink.SatCust = ctx.Settings.Satellites.SatelliteCustomizations.GetOrCreate(RadioLink.Sat.sat_id);
        RadioLink.TxCust = ctx.Settings.Satellites.GetOrCreateTransmitterCustomization(selectedTx);
        ctx.Settings.Satellites.LoadEchoCalibration(RadioLink.TxCust);
        RadioLink.ObserveSatellite(ctx.SdrPasses);
        isTerrestrial = RadioLink.IsTerrestrial; 
      }

      if (!isTerrestrial)
      {
        RadioLink.DownlinkDopplerCorrectionEnabled = true;
        RadioLink.DownlinkManualCorrectionEnabled = true;
        RadioLink.UplinkDopplerCorrectionEnabled = true;
        RadioLink.UplinkManualCorrectionEnabled = true;
      }

      RadioLink.ComputeFrequencies();
    }

    internal void RestoreAfterQ65Cat()
    {
      SuppressCatTuneFeedback();
      RadioLinkToRadio();
      UpdateTxButton();
    }

    private void RadioLinkToRadio()
    {
      if (ctx.CatControl.Q65CatActive) return;
      // An uplink-only local record must not disturb the receive side. Only
      // touch the slicer/RX CAT path when a real downlink exists.
      if (RadioLink.HasDownlink)
      {
        if (ctx.Slicer != null)
          ctx.Slicer.NewMode = RadioLink.DownlinkMode;
        ctx.CatControl.Rx?.SetRxMode(
          RadioLink.DownlinkMode);

        if (ctx.Settings.Transverter.SdrOffsetEnabled)
          XverterSetSlicerFrequency();
        else
          SetSlicerFrequency();

        if (ctx.CatControl.Rx != null)
          SendCatRxFrequency(
            RadioLink.CorrectedDownlinkFrequency + AfcCatRxOffset,
            afcCalibrationActive ? AfcCatWriteSource.Calibration :
            ctx.Settings.Afc.Enabled &&
              AfcController.Snapshot.Control == AfcControlMode.Auto &&
              Math.Abs(AfcRxOffset) > 0.5
                ? AfcCatWriteSource.Afc
                : AfcCatWriteSource.SatelliteModel);
      }

      if (RadioLink.CorrectedUplinkFrequency != 0 &&
          ctx.CwTransmit?.TxCatWritesFrozen != true)
      {
        ctx.CatControl.Tx?.SetTxMode(
          RadioLink.UplinkMode);
        ctx.CatControl.Tx?.SetCtcssTone(
          RadioLink.CtcssTone,
          RadioLink.CtcssEnabled);

        if (ctx.CatControl.Tx != null)
          SendCatTxFrequency(
            RadioLink.CorrectedUplinkFrequency);
      }

      // refresh the LED labels so the yellow "no matching CAT band" state tracks the active RF
      var transverter = ctx.Settings.Transverter;
      if (transverter.RxCatOffsetEnabled || transverter.TxCatOffsetEnabled)
        ctx.PresentationOrNull?.ShowCatStatus();
    }

    private long QuantizeCatHz(double frequencyHz) =>
      CatControlEngine.QuantizeCatFrequency(
        frequencyHz,
        ctx.Settings.Cat.TuningStep,
        ctx.Settings.Cat.MicrowaveTuningStep);

    private void SendCatRxFrequency(double rxRf,
      AfcCatWriteSource source = AfcCatWriteSource.SatelliteModel)
    {
      if (ctx.CatControl.Q65CatActive) return;
      var transverter = ctx.Settings.Transverter;
      double catFrequency = rxRf;
      if (transverter.RxCatOffsetEnabled)
      {
        var band = transverter.GetCatBand(rxRf);
        if (band == null)
        {
          Serilog.Log.Warning(
            "RX CAT transverter offset enabled but no CAT band matches RF {RfHz:n0} Hz — skipping CAT command",
            rxRf);
          return;
        }

        catFrequency -= band.LoOffset;
      }

      long catHz = QuantizeCatHz(catFrequency);
      AfcCatTimeline.RecordRequest(catHz, DateTime.UtcNow, source);
      lastAfcExpectedRf = rxRf;
      ctx.CatControl.Rx?.SetRxFrequency(catHz);
    }

    private void SendCatTxFrequency(double txRf)
    {
      if (ctx.CatControl.Q65CatActive) return;
      var transverter = ctx.Settings.Transverter;
      double catFrequency = txRf;
      if (transverter.TxCatOffsetEnabled)
      {
        var band = transverter.GetCatBand(txRf);
        if (band == null)
        {
          Serilog.Log.Warning(
            "TX CAT transverter offset enabled but no CAT band matches RF {RfHz:n0} Hz — skipping CAT command",
            txRf);
          return;
        }

        catFrequency -= band.LoOffset;
      }

      ctx.CatControl.Tx?.SetTxFrequency(QuantizeCatHz(catFrequency));
    }

    // True when RX CAT transverter offset is enabled but the current downlink RF falls outside
    // every configured CAT band — no CAT frequency is being sent in this state.
    public bool IsRxCatTransverterOutOfBand =>
      RadioLink.HasDownlink &&
      ctx.Settings.Transverter.RxCatOffsetEnabled &&
      ctx.Settings.Transverter.GetCatBand(RadioLink.CorrectedDownlinkFrequency) == null;

    // True when TX CAT transverter offset is enabled but the current uplink RF falls outside
    // every configured CAT band — no CAT frequency is being sent in this state.
    public bool IsTxCatTransverterOutOfBand =>
      RadioLink.CorrectedUplinkFrequency > 0 &&
      ctx.Settings.Transverter.TxCatOffsetEnabled &&
      ctx.Settings.Transverter.GetCatBand(RadioLink.CorrectedUplinkFrequency) == null;

    public string GetRxCatTransverterOutOfBandMessage() =>
      $"RX CAT transverter offset is enabled, but no CAT transverter band covers the downlink frequency ({RadioLink.CorrectedDownlinkFrequency:n0} Hz). No frequency is being sent to the radio.";

    public string GetTxCatTransverterOutOfBandMessage() =>
      $"TX CAT transverter offset is enabled, but no CAT transverter band covers the uplink frequency ({RadioLink.CorrectedUplinkFrequency:n0} Hz). No frequency is being sent to the radio.";

  }
}
