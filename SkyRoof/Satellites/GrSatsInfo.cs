namespace SkyRoof
{
  public class GrSatsInfo
  {
    public string? satellite_name { get; set; }
    public string? transmitter_name { get; set; }
    public double? af_carrier { get; set; }
    public string? modulation { get; set; }
    public double? baudrate { get; set; }
    public double? deviation { get; set; }
    public string? framing { get; set; }
    public string? telemetry { get; set; }   // real decoder name; null for ax25/csp/none
    public long? frequency_hz { get; set; }  // optional satyaml transmitter frequency, never inferred from NORAD
    public string? transport { get; set; }   // TM short KISS / other upper-layer transport
    public int[]? virtual_channels { get; set; }
    public string? precoding { get; set; }    // e.g. "differential" (authoritative differential-vs-coherent)
    public string? rs_basis { get; set; }     // Reed-Solomon field basis: "conventional" / "dual"
    public int? frame_size { get; set; }      // RS/CCSDS frame length in bytes (e.g. 223)
    public string? convolutional { get; set; }  // CCSDS Concatenated conv convention (e.g. "CCSDS uninverted")
    public int? rs_interleaving { get; set; }   // CCSDS RS interleaving depth (1/2/4)
    public string? scrambler { get; set; }      // CCSDS scrambler: "CCSDS" / "none"
  }
}
