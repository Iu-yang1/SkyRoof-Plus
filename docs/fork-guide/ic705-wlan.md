# IC-705 native WLAN setup — v2.0.6

[简体中文](../zh-cn/fork-guide/ic705-wlan.md)

Embedded SkyCAT uses a private named pipe to the authenticated Direct LAN CI-V/audio session, not a separate radio login. This page covers Standalone; Station Device is an alternative.

## Radio setup

Connect computer and radio to the same network. MENU → SET → WLAN Set: enable WLAN, choose Station (Connect to Network), record IPv4. Remote Settings: enable Network Control, configure network user/password and UDP control/serial/audio (defaults 50001/50002/50003). CI-V address A4h. Connectors → WLAN AF/IF Output: AF initially. For network TX set DATA OFF MOD and DATA MOD to WLAN and adjust WLAN MOD Level against ALC. [Icom IC-705](https://www.icomjapan.com/lineup/products/IC-705/).

## SkyRoof

| Section | Setting | Value |
|---|---|---|
| Icom LAN Spectrum | Scope radio model | IC-705 |
| Icom LAN Spectrum | Scope source / control path | Direct LAN / Auto |
| Icom LAN Spectrum | Radio IPv4 address | Actual radio IP |
| Icom LAN Spectrum | Direct LAN control port / CI-V LAN port | 50001 / 50002 |
| Icom LAN Spectrum | Direct LAN username / password | Radio network credentials |
| Icom LAN Spectrum | Scope band | Main |
| CAT Control → Embedded SkyCAT | Enable Embedded SkyCAT / Radio Model | True / IC-705-wireless (30850) |
| CAT Control → Embedded SkyCAT | IC-705 Native WLAN (experimental) | True |
| CAT Control → Embedded SkyCAT | CI-V Serial Port | Not required |
| CAT Control → RX CAT / TX CAT | Enabled / Use Embedded SkyCAT | True / True |
| Icom Direct LAN → Receive audio | AF Transmission (RX) / RX sample rate / codec | True / 48 kHz / LPCM 1ch 16bit |
| Icom Direct LAN → Receive audio | Speaker | Local playback endpoint |
| Icom Direct LAN → Transmit audio | MOD Transmission (TX) | Enable when testing TX |
| Icom Direct LAN → Transmit audio | TX sample rate / codec | 48 kHz / LPCM 1ch 16bit |
| Icom Direct LAN → Transmit audio | Voice AGC | Off for digital modes |

**Configure the radio IP only under Icom LAN Spectrum.** 4532/4534/4535/4537/4538 are local SkyCAT endpoints, not radio network ports. Save settings, open Icom LAN Spectrum and click START if needed. Close competing WLAN/RS-BA1 sessions.

For native AF choose the internal decoder audio source. For IF, set radio output to IF and IF-to-AF source to AuthenticatedLanIf at 48 kS/s; AF decoders need demodulated audio rather than raw 12-kHz IF. Scope and native AF are not wideband IQ.

## Station

Select the native Icom LAN Device backend and configure SKYROOF_ICOM_LAN_HOST, SKYROOF_ICOM_LAN_PORT, SKYROOF_ICOM_LAN_USERNAME, SKYROOF_ICOM_LAN_PASSWORD, SKYROOF_ICOM_LAN_MODEL (optional IC-705), SKYROOF_ICOM_LAN_RX_RATE=48000, SKYROOF_ICOM_LAN_RX_CODEC=4, SKYROOF_ICOM_LAN_TX_RATE=48000. [Station setup](station-quickstart.md).

## Hardware acceptance

Check authentication, bidirectional frequency/mode, MAIN scope, AF and meters. Right-click the AF slider/label for hardware AF gain and confirm readback. Then test PTT, TX audio and RX recovery on reconnect with a dummy load. IC-705 is single-receiver/half-duplex with three fixed-edge presets per supported range, not IC-9700 SAT/full duplex. CI simulation is not field WLAN/RF acceptance.

[Implementation notes](../architecture/icom705-native-wlan-skycat.md)
