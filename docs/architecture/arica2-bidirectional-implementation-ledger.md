# ARICA-2 bidirectional telemetry — implementation ledger

Base: master 364474c15d68d922cd63b9403f0af86e5f3744b2. Development branch only; not a release.

## Sources

- Aoyama Gakuin University official amateur mission protocol: https://sakamotolab.phys.aoyama.ac.jp/research/current_space/ARICA-2/amateur
- User-supplied ARICA-2IMG_Decode_v4.py, inspected and executed locally; not redistributed in this repository.
- G3RUH multiplicative scrambling polynomial x^17 + x^12 + 1; HDLC LSB-first, zero insertion, NRZI then scramble. Cross-modem audio interoperability remains unverified.

## Verified observations

- The uplink comprises 19 application bytes plus CRC-16/X-25 FCS in little-endian order. KISS transport omits FCS. Independent Python CRC calculations agree with the three official examples (15 E5, BE D5, 98 73).
- Image downlink: 3-byte header and 97-byte data, 11-bit packet ID, 1–325. Command ID is the last team command number, not a proven globally unique capture identity. Keep separate candidate groups and retain conflict diagnostics.
- The v4 raw JPEG header template is 602 bytes, and its JPEG-only header is 595 bytes. Deleting offsets 0, 97, 194, 291, 388, 485, 582 yields the JPEG-only header byte-for-byte. After circular data alignment the logical blocks are 1 restart counter + 96 JPEG bytes. This is not the original RF frame boundary.
- Independent local Pillow 12.3.0 test: a synthetic 640 x 480 JPEG using matching quantization, Huffman, SOF/SOS and DRI tables contained 119 restart markers. Original 7630 bytes; interleaved 7710 bytes. Circular placement at packet 325 offset 33. Independent Python reconstruction returned the exact JPEG bytes; original v4 returned 31167 bytes with the original JPEG as its prefix and identical decoded pixels. This is not an actual satellite recording and does not validate incomplete-image recovery.
- Independent Python G3RUH symbol vector: official AAA request, 32 leading and 4 trailing flags, zero initial NRZI and scrambler history, 457 symbols, SHA256 C3BEA2D3ED74DE4C67A7784CA839F5C8127C9851ACF3807E747C68AFBF66978B (one byte per symbol). This is a digital-stage regression vector, not an independent TNC waveform acceptance.

## Implementation status

- P0: application uplink commands, FCS, KISS encoding and incremental data parser, G3RUH digital symbol encoder implemented. No radio-facing TX route, pulse shaping, external TNC connection, response parser or PTT transaction yet.
- P1: image packet ID validation, per-command storage, duplicate/conflict reporting, per-group counts, contiguous ring extraction implemented. Incomplete image recovery, explicit cross-command association, snapshot persistence, message slots, UI and reporting remain.
- P2: beacon detection, mission timing, Doppler TX/RX switching, native/Desktop/Web/Station integration, final CI and RF testing remain.

C# regression fixtures are present in VE3NEA.Dsp.Tests; no .NET SDK available in the authoring runtime, so they have not been executed. Actual 634-frame log must be replayed before claiming compatibility. No RF transmission or merge performed.

Official December 2026 schedule: image mission on weekends, no uplink on weekdays or outside published amateur mission windows. Do not automatically transmit on receive-only KISS clients. When wiring TX, preserve explicit operator requests, station PTT ownership, response timing and actual mission restrictions.


## Subsequent implementation checkpoint

The operator approved the UI and operation design. The current branch adds:
- Message response decoder for normal AX.25 UI frames and known response strings; request-bound mailbox state for up to 20 slots. Confirm fragments update positive entries only; no fabricated empty slots. Compact nonstandard callsign framing and real multi-frame replay still need validation.
- Gaussian-shaped baseband and continuous-phase complex IQ generation; default 48000 sample/s, BT 0.5, deviation 1200 Hz (h=0.5). These are configurable design defaults, not verified IC-9700 or SoundModem waveform parameters.
- Capture sessions, per-command candidates, conflict evidence, KISS import/export, atomic session checkpoint and latest-session restore. Duplicate identical packets are not stored in this product log; use the existing telemetry archive for full RF evidence. Separate captures must be started explicitly when image identity changes; no automatic cross-command merge.
- WinForms receive-side workspace attached to TelemetryPanel on NORAD 68796. Valid live CRC frames feed the image and message views; replay does not contaminate the active capture. Native JPEG decode is a candidate preview, not proof of complete recovery. UI changes not yet visually inspected in Windows.
- One-shot transaction state model with mission/pass matching, receive-window duration checks, stop acknowledgement, request/response association, and timeout; this is NOT a connected radio backend. Station device lease, CAT/PTT release, Doppler control and TNC transport remain to be integrated.
- New C# regression fixtures for messages, capture logs, checkpoints, Gaussian waveform and transaction state. They are not executed in this environment.

Independent Python checks executed in current session: all three official CRCs (15e5, bed5, 9873), 457 G3RUH symbols with matching SHA256, official saved response AX.25 address/control/PID, reported renewal/Confirm grammar, normalized Gaussian kernel, constant-envelope IQ and 1200 Hz steady-symbol deviation. Python-equivalent tests are not C# execution or RF validation.

References: official protocol https://sakamotolab.phys.aoyama.ac.jp/research/current_space/ARICA-2/amateur ; JAMSAT https://www.jamsat.or.jp/?page_id=2777 ; published response examples https://community.libre.space/t/arica-2-message-box-09-29-10-13/15345/ .

Remaining: native partial JPEG restart recovery; actual sample replay; robust image association and useful interval priority; full message/UI actions; Station and Web integration; external KISS TX and independent TNC cross-check; beacon detector, task schedule input and Doppler/RX restoration; final localization/scaling, build, CI and aislop. No actual RF transmission or final merge. Local SDK and aislop absent; direct git clone unavailable (DNS). No claim of completed P0-P2.


## P0–P2 integration checkpoint (2026-12-07)

- P0: native Gaussian baseband playback through Station timed Device TX, FM/FM-D path, explicit operator request, active NORAD/job and elevation validation, Device lease and PTT readback. Simplex tracking follows downlink while idle and restores downlink after TX; protocol fields appended. External KISS client exists, but an externally owned modem/PTT RF route has not been integrated or accepted.
- Local official application interoperability: incremental loopback-only KISS input -> DSP owner queue -> Station signal bus -> validated image/message request -> the same Station TX path. Operator arms one request during a marked receive window. STOP, new authorization and configuration changes invalidate queued KISS requests. This is not permission for arbitrary KISS payload RF TX. No TCP or real TNC end-to-end test has run yet.
- P1: native restart-interval recovery with sparse circular packet storage and neutral-gray intervals for missing entropy. Actual source header fingerprint FNV-1a 41a99ea3, 595 bytes. Independent Python/Pillow synthetic test completed: full input recovers all 120 intervals exactly; removing RF packets 10,20,30 recovers 110/120 intervals and a strictly decodable 640x480 image. This does not establish real sample compatibility or missing-SOI recovery. Cross-command automatic association remains unimplemented; command ID is not proof of image identity. Group recommendation currently ranks missing RF packet counts, not JPEG recovery gain.
- P2: new StationArica2 gRPC service with persistent capture, image/message snapshots, mission configuration, one-shot Send/Stop; authenticated Host HTTP/native RPC integration; Web telemetry panel when NORAD 68796 selected; remote Desktop docked ARICA-2 workspace with image, message, logs and settings. Legacy local TelemetryPanel remains receive-oriented. UI build and real Windows/browser inspection are pending.
- CW: standalone identified-lane end candidate detector and regression cases added; no live decoder-lane binding, verified automatic window wait/dispatch, or real beacon test yet. Manual operator window confirmation remains the connected TX route. Published task intervals entered manually; current December schedule is image-only on weekends. Message mission 15-second receive window follows JAMSAT guidance; image window timing is not independently validated.
- Added C# protocol, partial JPEG, KISS round-trip and beacon regression fixtures; these were NOT executed here. No real RF, SoundModem interoperability, actual 634-frame replay, integrated Device simulation, full CI, UI localization/DPI acceptance, or aislop results. .NET SDK and aislop unavailable locally and git clone blocked by DNS in authoring runtime. Do not mark P0–P2 complete or merge/release on this checkpoint.


## Remaining feature implementation and CI candidate (2026-12-07)

- Cross-command candidate association: require two distinct matching payloads with at least 32 distinct byte values each and no conflicting overlapping position; revoke derived association on new contradictory evidence. Raw capture evidence remains separate. Associated source IDs appear in Desktop/Web. Repair-group recommendation prioritizes missing RF packets adjacent to known data; this is a heuristic, not a measured JPEG information-gain score.
- CW integration: Station consumes existing CW result frames, matches committed JS1YSD text with a verified CW track, resets evidence on target/session change, uses recent last-seen timestamps and silence to estimate an end. A user-initiated send can wait for a candidate window; STOP/configuration changes/new transmissions invalidate authorization, valid GMSK downlink closes the candidate. This remains experimental pending real beacon replay and false-trigger measurement. Manual confirmation remains available. Operator-published mission schedule remains the source of authorized times.
- External KISS backend: a selectable audio-only modem path with Station-owned digital PTT lease, watchdog renewal and RX restore. Configure the station environment variables SKYROOF_ARICA2_TNC_HOST (default 127.0.0.1), SKYROOF_ARICA2_TNC_PORT (8101), SKYROOF_ARICA2_TNC_LEAD_MS (150), SKYROOF_ARICA2_TNC_HOLD_MS (1500). Configure TNC for 4800 G3RUH, disable TNC PTT/VOX, and select the external flat FM data audio input on the radio. KISS receipt is explicitly queued-unverified; there is no modem playback or RF acknowledgment in KISS. Native telemetry receiver remains the receive source. Real SoundModem/Direwolf TX interoperability is not yet proven; tune timing and audio using a dummy load/independent receiver before RF use.
- Added candidate merge/revocation and loopback TCP KISS tests to existing protocol, capture, waveform, transaction, beacon and partial JPEG fixtures. These new C# tests are awaiting CI execution. The original uploaded 634-frame log could not be retrieved from the accessible library; the official public sample download also failed to resolve in this environment. Real-recording replay remains outstanding.
- CI candidate: request compile, remote build/device simulation, browser and quality checks via the repository's pull-request workflows. No build success, UI acceptance, on-air operation, signed-commit verification or merge is claimed by this checkpoint.

Official references rechecked 2026-12-07: https://sakamotolab.phys.aoyama.ac.jp/research/current_space/ARICA-2/amateur and https://www.jamsat.or.jp/?page_id=2777 . Current published December operation is weekend image recovery, not weekday uplink or a concurrent message mission.
