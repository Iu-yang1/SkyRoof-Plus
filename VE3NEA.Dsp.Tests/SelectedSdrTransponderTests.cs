using SkyRoof;
using Xunit;
using Outcome = SkyRoof.RadioLink.WidebandClick;

namespace VE3NEA.Dsp.Tests;

public sealed class SelectedSdrTransponderTests
{
  private static RadioLink Link(bool invert = true)
  {
    var link = new RadioLink {
      IsTerrestrial = false, DopplerFactor = .000021,
      Tx = new SatnogsDbTransmitter {
        downlink_low = 435_500_000, downlink_high = 435_550_000,
        uplink_low = 145_900_000, uplink_high = 145_950_000, invert = invert
      },
      TxCust = new TransmitterCustomization(), SatCust = new SatelliteCustomization()
    };
    link.DownlinkBaseOffset = 700;
    link.UplinkBaseOffset = -480;
    link.DownlinkDopplerCorrectionEnabled = link.UplinkDopplerCorrectionEnabled = true;
    link.DownlinkManualCorrectionEnabled = link.UplinkManualCorrectionEnabled = true;
    link.DownlinkManualCorrection = 200;
    link.UplinkManualCorrection = 81;
    link.XitOffset = 40;
    link.ComputeFrequencies();
    return link;
  }

  [Theory]
  [InlineData(true, 0)]
  [InlineData(false, 9_200)]
  [InlineData(true, 50_000)]
  public void SelectedPassbandUsesCorrectedRfAndExistingLink(bool invert, int position)
  {
    var link = Link(invert);
    link.RitEnabled = true;
    link.RitOffset = 130;
    link.ComputeFrequencies();
    double clicked = (435_500_700 + position) * (1 - .000021) + 200;
    Assert.Equal(Outcome.Tuned, link.TuneSelectedSdrDownlink(true, link.Tx, clicked, false));
    Assert.Equal(clicked, link.CorrectedDownlinkFrequency, 5);
    double tx = (invert ? 145_950_000 - position : 145_900_000 + position) - 480;
    Assert.Equal(tx * (1 + .000021) + 81 + 40, link.CorrectedUplinkFrequency, 5);
    Assert.False(link.IsTerrestrial);
    Assert.False(link.RitEnabled);
    Assert.Equal(position, link.TransponderOffset, 5);
  }

  [Fact]
  public void RepeatedOrBusyClickCannotFallThroughToAnotherLabelOrTerrestrial()
  {
    var link = Link();
    double rx = link.CorrectedDownlinkFrequency, tx = link.CorrectedUplinkFrequency;
    Assert.Equal(Outcome.Consumed, link.TuneSelectedSdrDownlink(true, link.Tx, rx, false));
    Assert.Equal(Outcome.Consumed, link.TuneSelectedSdrDownlink(true, link.Tx, rx + 1_000, true));
    Assert.Equal(rx, link.CorrectedDownlinkFrequency);
    Assert.Equal(tx, link.CorrectedUplinkFrequency);
  }

  [Fact]
  public void OutsideOrUnselectedKeepsLegacyClickDispatch()
  {
    var link = Link();
    double rx = link.CorrectedDownlinkFrequency;
    Assert.Equal(Outcome.OutsideSelection, link.TuneSelectedSdrDownlink(true, link.Tx, rx - 1, false));
    Assert.Equal(Outcome.OutsideSelection, link.TuneSelectedSdrDownlink(false, link.Tx, rx, false));
    Assert.Equal(Outcome.OutsideSelection, link.TuneSelectedSdrDownlink(true, new(), rx, false));
    Assert.Equal(Outcome.OutsideSelection, link.TuneSelectedSdrDownlink(true, null, rx, false));
    link.Tx!.downlink_high = link.Tx.downlink_low;
    Assert.Equal(Outcome.OutsideSelection, link.TuneSelectedSdrDownlink(true, link.Tx, rx, false));
    Assert.Equal(rx, link.CorrectedDownlinkFrequency);
  }
}
