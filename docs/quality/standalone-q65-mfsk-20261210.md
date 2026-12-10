# Standalone Q65 / MFSK / timed TX candidate

## Scope
- Original MainForm, View > Q65 RX / TX: independent DockContent, UTC-slot receive, SDR AF or input soundcard, selectable output endpoint, Q65 modes, AF waterfall, decoded rows, manual message macros, odd/even timed TX and halt.
- Orekit DE430 Moon observations and two-station light-time / frequency ratios, local and remote grids, RF frequency. The values are display-only; no automatic radio retuning is claimed.
- MFSK 0.17.0 development candidate pinned at 8ce588da3c77178eb0e599236870852bccd5fe6b, C ABI v3 header blob identical to previous 0.16.1 pin. Desktop and integrated DSP stage DLL, licenses and source provenance; FT4 legacy adapter preserves callback columns and uses MFSK when present. Legacy isolated builds without the staged DLL can still use the previous Fortran adapter. FT4 MFSK waveform start is 300 ms after UTC slot.
- Timed TX: preserve 80 ms first-frame deadline; earlier preparation and key, remove redundant native-Icom PTT readback; delayed ACK simulation. Standalone Q65 sends a single manually selected slot, not an automatic QSO sequencer; PTT ownership, cancellation and independent RX confirmation are checked.
- RX time anchor is the AF block delivery timestamp, not a measured ADC timestamp. WASAPI TX deadline is AF submission, not a verified RF start time; calibrate AF delay on hardware. No physical or live EME validation in this candidate.

## Acceptance
1. Compile Check desktop build, tests, installed mfsk.dll, and native dependency provenance.
2. Remote native FT4 directed-message and Q65 round trips, all submode geometry and PCM timing.
3. Packaged media integration delayed CAT ACK / PTT STOP / exact PCM first-frame timing without relaxing existing 80 ms gate.
4. Open/close/reopen Q65 independently of FT4 and other panels, dock persistence, DPI/layout and audio endpoint selection; select different submode and restart RX to apply settings.
5. Compare 432/1296 MHz Moon Az/El, dual-station Doppler and delay against known Orekit results. Real AF clock, RF and Q65 EME QSO remain operator tests.
6. aislop quality gate. No release until candidate validation and user review. No new release request.

MFSK main and TX-5DR PRs are intentionally unchanged; the immutable development pin allows testing the new library before merging unrelated backports. Full standalone Q65 automatic QSO and automatic CAT Doppler application remain follow-up tasks.
