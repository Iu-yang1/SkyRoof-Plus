# IC-705 native WLAN / SkyCAT integration — development checkpoint

## Scope
One authenticated radio session owns control UDP, CI-V and negotiated RX/TX audio. SkyCAT's isolated worker consumes a same-user named pipe instead of a virtual COM device. The UDP event loop alone sends CI-V commands, including sequence and retransmission history updates. A broken pipe or CAT reply timeout retires the session. Existing serial CAT remains the default.

## Configuration (development build only)
1. On IC-705 enable WLAN and Remote Settings; configure the radio user, password and control port. CI-V address A4 is required by the current rig JSON.
2. Select Icom LAN Spectrum model IC-705, source Direct LAN, actual IPv4, control port (default 50001), user and password.
3. Select Embedded SkyCAT model IC-705-wireless (30850), enable Native WLAN and Embedded SkyCAT. Select Embedded SkyCAT for RX/TX CAT.
4. For transmit audio select WLAN as DATA OFF MOD/DATA MOD on the radio; native bridge deliberately serializes all acknowledged commands in SkyCAT. Direct LAN background commands are not sent concurrently with SkyCAT CI-V transactions; when enabled, automatic MOD preparation is handled by the command owner. Use a dummy load for first RF validation.
5. Select AF or 12 kHz IF on the radio to match the receiving application. Neither provides wideband complex IQ.

## Capability boundary
- Basic frequency/mode, simplex/split, PTT, CTCSS, scope 27 10/11 exist in the IC-705-wireless rig definition. Network integration and local bridge are candidates, not hardware verified.
- RX/TX PCM, native scope waveform, IF-to-AF, external audio/VAC digital modes use the existing Direct LAN media pipeline; verify with radio and negotiated formats.
- IC-705-specific RF gain, meter, filter, CW keying, scope and Station/Device paths are adapted separately from the IC-9700 extensions; hardware and complete business regression remain pending. No implied parity.
- Single receiver, no full duplex/SAT main/sub simultaneous operation. Rotators/external SDR use their own transports. Do not run a competing RS-BA1/kappanhang session.
- Direct LAN standalone MOD codec now uses IC-705 0117/0118/0119 and WLAN=03, IC-9700 remains 0114/0115/0116 LAN=05. No automatic write for an unverified model.

References: Icom IC-705 CI-V Reference Guide and Advanced Manual; official RS-BA1 Version 2 capability page https://www.icomjapan.com/lineup/options/RS-BA1_Version2/

## Acceptance
Local injected transport and pipe tests, byte-vector MOD tests, Windows build, then physical WLAN login, read frequency/mode and waterfall, RX AF/IF audio, PTT on/off and loss/reconnect with dummy load, TX audio/modulation and CTCSS. Physical validation is pending. No release or master merge.

## Native digital audio and station controls
- Desktop FT4 and CW can select Icom native AF, SSTV can select Icom LAN/WLAN AF, and Q65 uses the shared native AF pipeline. Select IF-to-AF in the existing IF settings if the radio is providing 12 kHz IF.
- For TX, select Native Icom TX in FT4 settings or the Icom LAN/WLAN native TX endpoint in Q65 and SSTV. Enable Direct LAN transmit audio and WLAN modulation on the radio. Finite digital PCM is paced in the authenticated session and bypasses the voice AGC and microphone jitter queue. FT4 tune generates a continuous phase tone, under the existing PTT owner.
- Native Device authenticates the model before applying CI-V operations. `SKYROOF_ICOM_LAN_MODEL` is optional (Auto by default); desktop and web radio parameter controls consume the authenticated model readback. IC-705 uses MAIN only, three edge presets and its own frequency range table.
- These are development paths pending new-head CI and physical IC-705 WLAN verification. The real CAT/UDP/PCM integration tests are not evidence of over-the-air RF transmission.

## Remaining-work checkpoint
- Station native parameter validation now runs inside the authenticated model adapter (including IC-705 range 1–17 and 100-Hz edge spacing). Native IC-705 remote desktop/web expose AF_GAIN, WLAN_MOD_LEVEL, DATA_OFF_MOD and DATA_MOD with independent readback; these additions are not SkyCAT auxiliary-port commands.
- Desktop telemetry and recorder expose native Icom AF without an extra WASAPI capture. Recorder Auto selects SDR, running IF->AF, configured native AF, then RS-BA1. Raw network IF must instead use the shared IF path; native AF is not wideband IQ. Telemetry resets its converter on the supplied discontinuity flag. Ordinary WAV recording concatenates delivered audio blocks; it does not reconstruct missing samples.
- Native FT4 verifies selected slot parity again before PTT and before starting PCM. Shared CAT-owner MOD replies may update desktop diagnostics without emitting a competing correction.
- Pending validation: new-head Windows build, aislop, native parameter UDP/Station end-to-end exercise, reconnect/PTT fault injection and actual IC-705 RF/AF/IF acceptance. Dedicated local SkyCAT hardware AF-gain controls remain separate from the native Station parameter interface.

## Local AF gain and reconnect checkpoint
- IC-705 and IC-705-wireless use CI-V 14 01, with the same serialized CAT owner as frequency/PTT. SkyCAT accepts `U AF_GAIN 128` and `U AF_GAIN_READ`; the loopback Switch endpoint accepts `SET AF_GAIN 0128` and `GET AF_GAIN` (packed BCD). Successful writes require a separate matching readback. IC-9700 Switch mappings are unchanged.
- Right-click the desktop AF slider or its label to select IC-705 hardware AF gain instead of the existing local/RS-BA1 software gain. Selection does not write to the radio; the slider waits for readback. The choice is session-local and does not redefine dB volume or alter saved audio settings.
- Device publishes replacement CAT sessions under the command lock, recovers any journaled PTT before accepting other commands, and invalidates prior radio-state caches. IC-705 Foundation loopback exercises authentication, CI-V parameters, timeouts and fresh-session PTT release. This is not yet a combined Device/Station/Web or physical RF validation.
- Remaining: complete native AF/IF-to-AF/AFC/telemetry joint business-chain regression, full IC-705 Device/Station/Web regression and final package/installation validation. Physical WLAN radio validation remains pending.

## Joint recovery and receive-chain regression
- The Windows Media integration harness now runs an independent IC-705 radio model after the existing IC-9700 tests. It applies PTT ON but drops the acknowledgement, verifies that the actual Device process preserves the journal, retires the grant, reconnects to the same simulated hardware, releases PTT once, confirms RX and verifies the old owner is absent and digital automation remains paused. AF gain, WLAN MOD and IC-705 range 17 edge 3 are verified before and after reconnect.
- When the package supplies Host/Station/DSP paths, the same IC-705 fixture also exercises authenticated SignalR JSON radio model/readback and parameter writes through real Host -> Station -> Device -> UDP processes. Standalone Media CI exercises the Device portion only.
- IF-to-AF now propagates the demodulator's discontinuity boundary to the clean-AF telemetry consumer without altering the existing PCM event contract. Mode changes, packet loss and restarted streams reset decoder history. Network signal-chain tests exercise reordering, loss, native AF and 12-kHz IF with AFC software correction and telemetry analytic conversion. This is a synthetic PCM/IQ regression, not a measured RF or satellite frame-decoding result.
- These new tests are pending new-head CI; package installation and physical WLAN acceptance are separate.
