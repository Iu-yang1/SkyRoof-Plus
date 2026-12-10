namespace SkyRoof;

// Snapshot of the actual session lifecycle, distinct from future operator
// Enable TX and Auto Seq preferences.
internal readonly record struct Q65ConsoleState(
    bool Receiving, bool TransmissionActive, bool AutomaticExchangeActive);
