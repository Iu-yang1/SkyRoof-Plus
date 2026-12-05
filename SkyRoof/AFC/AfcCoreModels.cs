using System;

namespace SkyRoof
{
  public enum AfcSignalLossPolicy { HoldLast, GentleRelease }
}

namespace SkyRoof.AFC
{
  // FT4 retains its legacy enum value only to reject old RX AFC requests
  // explicitly; no production estimator or servo supports this mode.
  public enum AfcSignalMode { FM, CW, SSB, FT4 }
  public enum AfcBurstKind { None, NoSignal, Presence, AbsoluteCandidate, StatisticalCandidate, RelativeCandidate }
  public enum AfcTrackingStage { Acquire, CoarseLock, FineTrack, Coast, Reacquire }
  public enum AfcControlMode { Off, Assist, Auto }
  public enum AfcLockState { Off, Acquiring, Locked, Coasting, Hold, Lost, Fault }

  public readonly record struct AfcObservation(
    AfcSignalMode Mode,
    DateTime SampleUtc,
    long Generation,
    double IfOffsetHz,
    double SigmaHz,
    double Confidence,
    bool HasAbsoluteReference,
    bool Ambiguous = false,
    float[]? SpectrumDb = null,
    double SpectrumMinHz = -6000,
    double SpectrumStepHz = 12000.0 / 511, double WindowSeconds = 0, DateTime WindowEndUtc = default,
    bool HasRelativeReference = false, double StatisticalOffsetHz = double.NaN,
    double StatisticalSigmaHz = double.NaN, DateTime RelativeReferenceUtc = default,
    long TargetTrackId = 0, AfcCwEnvelope? Envelope = null, AfcBurstKind BurstKind = AfcBurstKind.None);

  /// <summary>
  /// Immutable time-aligned CAT/control context for one AFC observation.
  /// Defaults match the legacy Observe overload and do not change servo math.
  /// </summary>
  public readonly record struct AfcObservationContext(
    double CatReadbackHz,
    int ConfiguredSign,
    double MaxCorrectionHz,
    double FmDeadbandHz,
    double ToneDeadbandHz,
    bool Transmitting,
    bool CatReadbackIsTimeAligned = true,
    bool ConfirmedOwnAfcReadback = false,
    bool CalibrationInProgress = false,
    int NominalSign = 0, bool UseRfResidual = false, double ModelRfHz = double.NaN, double CatUncertaintyHz = 0, bool AllowSsbRelative = false);

  public readonly record struct AfcSnapshot(
    AfcLockState State,
    AfcSignalMode Mode,
    AfcControlMode Control,
    double ObservedIfOffsetHz,
    double CorrectionHz,
    double ErrorHz,
    double Confidence,
    int MappingSign,
    DateTime LastObservationUtc,
    string Detail, AfcTrackingStage Stage = AfcTrackingStage.Acquire,
    double ResidualRateHzPerSecond = 0, double ResidualSigmaHz = double.NaN);
}
