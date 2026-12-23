using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using VE3NEA;

namespace SkyRoof
{
  public interface IControlEngineSettings
  {
    public int Delay {get; set; }
    public bool LogTraffic { get; set; }
    public int SendTimeout { get; set; }
    public int ReceiveTimeout { get; set; }
    public int ReconnectDelay { get; set; }
  }

  [Flags]
  public enum CatRadioRoles { None = 0, Rx = 1, Tx = 2, Embedded = 4 }

  public class CatSettings : IControlEngineSettings
  {
    [Description("Delay between the command cycles")]
    [DisplayName("Delay (ms)")]
    [DefaultValue(100)]
    public int Delay { get; set; } = 500;

    [DisplayName("Log Traffic")]
    [Description("Log command traffic for debugging")]
    [DefaultValue(false)]
    public bool LogTraffic { get; set; }

    [DisplayName("Send Timeout")]
    [Description("TCP send timeout in milliseconds")]
    [DefaultValue(1000)]
    public int SendTimeout { get; set; } = 1000;

    [DisplayName("Receive Timeout")]
    [Description("TCP receive timeout in milliseconds. Increase for high-latency networks or remote rigctld.")]
    [DefaultValue(3000)]
    public int ReceiveTimeout { get; set; } = 3000;

    [DisplayName("Reconnect Delay")]
    [Description("Milliseconds to wait between reconnect attempts after a connection is lost.")]
    [DefaultValue(5000)]
    public int ReconnectDelay { get; set; } = 5000;

    [DefaultValue(false)]
    [DisplayName("Ignore Dial Knob")]
    [Description("Tune only from the software")]
    public bool IgnoreDialKnob { get; set; } = false;

    [DefaultValue(10)]
    [DisplayName("Tuning Step (Hz)")]
    [Description("The frequencies sent to the radio will be rounded to this step.")]
    public int TuningStep { get; set; } = 10;

    [DefaultValue(1)]
    [DisplayName("Microwave Tuning Step (Hz)")]
    [Description("CAT frequency quantization at 1 GHz and above. Default 1 Hz preserves 1296/2400/5760/10368 MHz Doppler accuracy. Below 1 GHz the legacy Tuning Step remains unchanged.")]
    public int MicrowaveTuningStep { get; set; } = 1;

    [DefaultValue(100)]
    [DisplayName("Microwave CAT Cycle (ms)")]
    [Description("Maximum delay between control cycles at 1 GHz and higher. Default 100ms speeds LEO Doppler tracking; the normal Delay remains unchanged below 1 GHz. The actual radio transaction latency may be longer.")]
    public int MicrowaveCycleDelayMs { get; set; } = 100;

    [DefaultValue(Keys.None)]
    [DisplayName("Physical PTT Key")]
    [Description("Global keyboard/HID key used as momentary PTT: key down transmits and key up returns to receive. Use a dedicated key such as F13-F24 for a USB foot switch when available.")]
    public Keys PttHotkey { get; set; } = Keys.None;

    [DefaultValue(true)]
    [DisplayName("Suppress PTT Key")]
    [Description("Prevent the bound physical PTT key from also being delivered to the foreground application.")]
    public bool SuppressPttHotkey { get; set; } = true;

    [DisplayName("Embedded SkyCAT")]
    [Description("Run the pinned SkyCAT 1.8 engine inside SkyRoof, using one shared serial CI-V owner.")]
    [TypeConverter(typeof(ExpandableObjectConverter))]
    public EmbeddedSkyCatSettings Embedded { get; set; } = new();

    // Persist the operator's explicit release: a scope-only client must not
    // silently reconnect on its next poll or after a restart.
    [Browsable(false)]
    public bool RadioReleaseRequested { get; set; }

    internal bool RadioReleased => RadioReleaseRequested && !Embedded.Enabled
      && !RxCat.Enabled && !TxCat.Enabled;

    // Null is deliberately distinct from a known profile, particularly for
    // installations upgraded after releasing with the old one-way button.
    [Browsable(false)]
    public CatRadioRoles? ReleasedRadioRoles { get; set; }

    internal CatRadioRoles ActiveRoles =>
      (RxCat.Enabled ? CatRadioRoles.Rx : 0) | (TxCat.Enabled ? CatRadioRoles.Tx : 0) |
      (Embedded.Enabled ? CatRadioRoles.Embedded : 0);

    internal bool CanRestoreRadioRoles => RadioReleased && ReleasedRadioRoles is { } roles
      && roles != CatRadioRoles.None && (roles & ~(CatRadioRoles.Rx | CatRadioRoles.Tx | CatRadioRoles.Embedded)) == 0;

    internal bool CanOfferLegacyWorkerRestore => RadioReleased && ReleasedRadioRoles == null &&
      Embedded.Validate(validateDisabled: true) == null;

    internal bool TryRestoreLegacyWorkerOnly()
    {
      if (!CanOfferLegacyWorkerRestore) return false;
      // The operator explicitly accepted worker-only restore; RX/TX history is unknown.
      ReleasedRadioRoles = CatRadioRoles.Embedded;
      return TryRestoreRadioRoles();
    }

    internal bool TryRestoreRadioRoles()
    {
      if (!CanRestoreRadioRoles) return false;
      var roles = ReleasedRadioRoles.GetValueOrDefault();
      RxCat.Enabled = roles.HasFlag(CatRadioRoles.Rx);
      TxCat.Enabled = roles.HasFlag(CatRadioRoles.Tx);
      Embedded.Enabled = roles.HasFlag(CatRadioRoles.Embedded);
      RadioReleaseRequested = false;
      return true;
    }

    internal void RequestRadioRelease()
    {
      if (ActiveRoles != CatRadioRoles.None) ReleasedRadioRoles = ActiveRoles;
      else if (!RadioReleased) ReleasedRadioRoles = null;
      RadioReleaseRequested = true;
      RxCat.Enabled = TxCat.Enabled = Embedded.Enabled = false;
    }

    [DisplayName("RX CAT")]
    [Description("RX CAT via rigctld or embedded SkyCAT")]
    [TypeConverter(typeof(ExpandableObjectConverter))]
    public CatRadioSettings RxCat { get; set; } = new();

    [DisplayName("TX CAT")]
    [Description("TX CAT Control via rigctld.exe")]
    [TypeConverter(typeof(ExpandableObjectConverter))]
    public CatRadioSettings TxCat { get; set; } = new();

    public override string ToString() { return string.Empty; }
  }

  public class CatRadioSettings
  {
    [DefaultValue("127.0.0.1")]
    [Description("rigctld host")]
    public string Host { get; set; } = "127.0.0.1";

    [DisplayName("TCP Port")]
    [Description("rigctld port")]
    [DefaultValue((ushort)4532)]
    public ushort Port { get; set; } = 4532;

    [DefaultValue(false)]
    public bool Enabled { get; set; }

    [DisplayName("Use Embedded SkyCAT")]
    [Description("Connect this radio to the embedded SkyCAT service, ignoring the external Host/Port fields. Enable and configure Embedded SkyCAT first.")]
    [DefaultValue(false)]
    public bool UseEmbeddedSkyCat { get; set; }

    [DisplayName("Show Corrected Frequency")]
    [Description("Show the frequency with all corrections (True) or the nominal frequency (False)")]
    [DefaultValue(true)]
    public bool ShowCorrectedFrequency { get; set; } = true;

    public override string ToString() { return string.Empty; }
  }
}
