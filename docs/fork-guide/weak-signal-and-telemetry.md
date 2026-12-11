# Weak-signal, EME and satellite data workflows

[简体中文](../zh-cn/fork-guide/weak-signal-and-telemetry.md)

## Q65 / EME

Standalone Q65 is independent of satellite transponder selection. Configure CAT, SDR AF/soundcard/native Icom AF and accurate UTC. Open Q65 Console, Wide Graph and Astronomical Data; choose a supported period/submode matching the other station, set DX call/grid, RX/TX AF and report. Monitor first, then standard messages, Enable TX and optional Auto Seq. Halt TX cancels current/pending TX. AVG parity histories are separate; Clear Avg resets decoder averaging, not the spectrum display.

For EME set local/DX grids, transverter LO and Doppler mode. Check Orekit direction-dependent light-time/frequency ratios, common Moon visibility and actual CAT readback. Complete-period decode can defer TX; continuous intra-slot baseband dechirp and measured EME sensitivity are not claimed. [Q65 design](../architecture/q65-console-v2.zh-CN.md) · [Acceptance](../quality/q65-console-v2-acceptance.md).

## AFC

RX AFC V4 uses Adaptive (default), Fast and Sensitive, with short-window acquisition and confirmed estimation. FM, CW and identifiable SSB references can support estimation; ordinary suppressed-carrier speech cannot establish absolute carrier frequency. RX correction is transient; TX own-echo calibration independently confirms transmission identity rather than relying on a generic spectral peak. [AFC](afc.md) · [V4](../architecture/rx-afc-v4.zh-CN.md).

## Telemetry and replay

Choose actual signal domain: SDR IQ, 48-kS/s real 12-kHz IF or demodulated AF. Native AF feeds telemetry/recorder; shared IF uses conversion. Check CRC, CFO, SNR, archive original input and verify sample format/rate/protocol on offline replay. Replay is not live SatNOGS reception. ARICA-2 supports image packet recovery, requests and mailbox workflows; Station Desktop/Web supports native waveform/external KISS bidirectional tasks, while legacy Standalone supports reception. Operate within published mission opportunities; a queued request is not RF or satellite acknowledgement.

[Telemetry guide](telemetry-if-af.md) · [ARICA-2](../architecture/arica2-bidirectional-implementation-ledger.md) · [Offline decoder](../architecture/offline-telemetry-decoder-v1.zh-CN.md) · [CW](../users_guide/cw_console.md) · [SSTV](sstv-console.md)
