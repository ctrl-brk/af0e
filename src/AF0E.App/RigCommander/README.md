# Rig Commander

Lightweight **.NET console application** that exposes a simple HTTP API to control amateur radio equipment.

Currently supported devices:

- **Icom IC-9100** via CI‑V over USB
- **Yaesu FT-8x7** via CI‑V over USB
- **Yaesu FTX-1 series** via ASCII CAT over USB
- **K1EL WinKeyer 3 (WK3)** for CW keying

The server exposes an HTTP interface that allows automation, remote control, and integration with logging or contest software.

---

# Server

The server listens on:

```
http://localhost:5000
```

---

# Configuration

Example CI‑V radio configuration:

```csharp
var civ = new CivIcomSerial(
    portName: "COM3",
    baudRate: 19200,
    radioAddress: 0x7C,
    controllerAddress: 0xE0
);
```

Example WinKeyer configuration:

```
Port: COM5
Baud: 1200
Device: WinKeyer 3
```

## ADIF UDP reception

Configure multicast and unicast independently under `RigCommander:AdifUdp`:

```json
{
  "Enabled": true,
  "Multicast": {
    "Enabled": true,
    "Port": 2237,
    "Group": "224.0.0.1",
    "InterfaceName": ""
  },
  "Unicast": {
    "Enabled": true,
    "Ports": [2238]
  },
  "AcceptWsjtxFormat": true,
  "AcceptRawAdif": true,
  "LogUnknownFormats": true
}
```

WSJT-X can continue sending to `224.0.0.1:2237`. Configure S.A.T. in HRD mode
to send to the RigCommander PC's LAN IP on port `2238`. Additional unicast
ports can be added to `Unicast:Ports`. If `Ports` is omitted, unicast defaults
to `2238`; an explicitly configured list replaces that default. Allow the enabled UDP ports through
Windows Firewall on the appropriate network profile.

Set `Multicast:InterfaceName` to the adapter's name, for example
`"Ethernet 2.5Gb"`, to join through that adapter rather than letting Windows
choose. Matching is case-insensitive. The current IPv4 address is resolved on
each join attempt, including after network changes, so DHCP address changes
do not require editing the configuration. Leave it null or empty for automatic
selection. Automatic selection first prefers an active adapter whose name
contains `loopback` (case-insensitive) and has a usable IPv4 address, for
same-PC WSJT-X multicast. Otherwise it follows Windows' default multicast
rule: the lowest-metric IPv4 route to `224.0.0.0`. An explicitly configured
`InterfaceName` overrides this preference. Both modes log the selected
adapter's actual name and IPv4 address, plus the available adapters and their
status. The GUI also displays the listener's joined adapter name and IPv4
address, including automatic selections, and refreshes after reconnection.
Before an automatic join succeeds, it displays an awaiting-join status.
Adapter diagnostics appear at Information level in the Activity Log and application log. Changed
selections and adapter lists are logged again without repeating unchanged
details on every retry. If Windows cannot select a usable route, that failure
is reported; RigCommander does not guess another adapter.
WSJT-X must send multicast through the same interface.

If the configured adapter is missing, disconnected, or has no usable IPv4
address, the Activity Log and application log show its name and a list of
adapter names, status, and IPv4 addresses. Unchanged diagnostics are not
repeated every retry. Failed multicast joins retry every 30 seconds while
unicast reception continues independently. Once joined successfully (or
already a member), the retry loop stops. Network changes and sleep/resume
events recreate the socket and start a new join attempt.

Each port has its own IPv4 socket, bound to all local interfaces. Only the
multicast socket joins a group and permits port sharing; unicast sockets
reserve their ports exclusively to avoid competing receivers. Enabled ports
must be distinct. Each transport can be disabled independently, or `Enabled`
can disable all ADIF reception.

Both formats are accepted on every socket and use the same parsing, duplicate
suppression, and API forwarding pipeline. A failed bind or reconnection is
reported with its port without stopping other listeners. Packet details appear
at Debug level in the Activity Log. Every recognized raw ADIF or WSJT-X ADIF
packet is logged at Debug in both logs before parsing or duplicate suppression,
including its full payload, source format, sender, and receiving port. Line
breaks are escaped and duplicate or invalid records are included.
Failed multicast joins retry every 30 seconds;
known unavailable-route errors are logged at Debug, while unexpected join
failures remain warnings. Joining a group does not require WSJT-X to be running.
S.A.T.'s single-space packet is ignored as
non-ADIF. Records rejected by the mapper (for example, missing `BAND`) are
logged at Warning level in both logs with the rejection reason, source,
sender, and full ADIF payload. Line breaks are escaped as `\r` and `\n`
to keep each rejected payload in one log entry.

ADIF forwarding also preserves `SAT_NAME`, `FREQ_RX`, `BAND_RX`, `SAT_MODE`,
and `PROP_MODE`. Receive frequency uses the existing MHz-to-Hz conversion;
satellite and propagation values are uppercased, and the API normalizes
receive bands (for example, `2m`). These optional fields are stored and
returned with QSO details. Deploy the updated Logbook API as well as
RigCommander to persist all of these fields.

When upgrading an existing configuration, replace `AdifUdp:Port`,
`JoinMulticastGroup`, and `MulticastGroup` with the nested `Multicast` and
`Unicast` settings above. Leave the existing `Forwarding` block unchanged.

## Multiple radios

All configured `RigCommander:Profiles` are available at the same time.
Set a profile's `RadioName` to choose its URL name independently of `Name`,
which still selects the radio model and is used by `ActiveProfile`.
Radio names are case-insensitive, unique, and must contain only ASCII letters,
digits, `-` or `_`. If `RadioName` is omitted, it defaults to the profile's
`Name` for compatibility. Explicitly empty or invalid radio names are rejected.
No radio field is needed in request bodies.

For example, add `"RadioName":"desk"` to the `IC-9100` profile and
`"RadioName":"portable"` to the `FTX-1` profile, without changing their `Name`,
`Kind` or connection settings:

```http
GET /radios/desk/status
GET /radios/portable/frequency
POST /radios/portable/status
Content-Type: application/json

{"FrequencyHz":14250000,"Mode":"USB"}
```

Every existing radio command is available under this prefix: `status`,
`frequency`, `mode`, `nr`, `nb`, `att`, `apf` and `zin`, with the same methods,
payloads, responses and hardware capability restrictions as `/radio/...`.
For example, POST `/radios/desk/att` accepts `{"Enabled":true}`.
Unknown radio IDs return HTTP 404 and never select another radio.

GET `/radios` lists the available IDs:

```json
{"ok":true,"defaultRadio":"portable","radios":["desk","portable"]}
```

The existing `/radio/...` routes still target `ActiveProfile`, or the first
profile when it is unset. `ActiveProfile` continues to reference the profile's
`Name`, not `RadioName`. Explicit requests never change this default.
`/config` remains a single application-wide endpoint.

Each profile has one persistent driver instance and its own connection lock.
Serial ports open only when a command needs them, and close afterward.
Commands for the same radio are serialized; different radios can run concurrently.
Configure separate serial ports for independent radios. A communication failure
on one radio does not prevent requests to another.

WinKeyer configuration, endpoints and behavior are unchanged.

## Radio command logging

Debug intent entries describe each requested operation before its raw commands,
including target frequency, mode/filter, feature state, and status reads.
They describe attempts, not confirmed success. FTX-1 entries also explain CW
readback checks and APF settings preservation; FT-897 entries explicitly identify
unsupported NR/NB requests that send no command.

FTX-1 also logs each complete incoming CAT reply, including `?;`, with the
query being awaited (not necessarily the command that caused a rejection).
When Debug is enabled, it reads `RI0;` immediately before mode changes and logs
`RX`, `TX`, or `TX INHIBIT`. This diagnostic read does not block changes during
TX; state may change after the snapshot. Errors reading the diagnostic state
are surfaced through the existing endpoint error handling. With Debug disabled,
no extra state query is sent.

All radio drivers log outgoing commands at Debug level before writing to the
serial port. FTX-1 commands are logged as ASCII; FT-897 commands and complete
Icom CI-V frames (including addresses) are logged as hexadecimal bytes.
Command logging follows the application log level: set
`Serilog:MinimumLevel:Default` to `Debug`. No separate radio setting is required.

## Yaesu FTX-1

Every outgoing FTX-1 CAT command is logged at Debug level, including the serial
port and exact command (for example, `[FTX-1] CAT TX on COM7: MD03;`).
The TX entry records a send attempt before the serial write; write failures
continue to be reported by the existing error handling.

The `FTX-1` entry is included in `RigCommander:Profiles`. Set
`RigCommander:ActiveProfile` to `FTX-1` to make it the default for `/radio/...`,
or target it explicitly with `/radios/portable/...`. Its configuration uses the
verified **Enhanced COM Port (CAT-1)** settings below; adjust them for your radio:

```json
{
  "Name": "FTX-1",
  "RadioName": "portable",
  "Kind": "Yaesu",
  "Yaesu": {
    "PortName": "COM7",
    "BaudRate": 38400,
    "StopBits": 1,
    "DtrEnable": false,
    "RtsEnable": false,
    "ReplyDelayMs": 40,
    "ReadTimeoutMs": 1000
  }
}
```

The radio requires **MAIN firmware 1.08 or later**. Match `BaudRate` and `StopBits`
to the radio's CAT settings; `StopBits` accepts 1 or 2 and defaults to 2.
CAT-2 has one fixed stop bit and defaults to 4800 baud. Avoid enabling RTS/DTR
PTT or CW keying on a port used for CAT control.

The driver controls MAIN-side frequency (30 kHz through 470 MHz), mode, noise
reduction and noise blanker, and reads the radio's split flag. SUB-side control
is not exposed.

For **CW / CW-U and CWR / CW-L**, `Filter` selects software bandwidth presets:

| Filter | Width |
|--------|-------|
| 1 | 1200 Hz |
| 2 | 500 Hz |
| 3 | 250 Hz |

For example, `POST /radio/status` with `{"Mode":"CW","Filter":3}` selects 250 Hz.
Omitting `Filter` when setting CW mode selects preset 1. The driver disables
NAR before setting WIDTH and verifies the mode and bandwidth readback.
Status returns the matching preset for the actual WIDTH setting (including the
500 Hz CW default), or `null` for another width or when NAR is enabled manually.
Other modes ignore `Filter`, leave their bandwidth unchanged, and return `null`.

Enabling DNR or NB preserves an already enabled level; when off, it
enables level 1. Disabling sets level 0. Automatic CAT information is disabled
on connection because the application polls status.

Profiles named `FTX-1` select the new driver (case-insensitive). Other Yaesu
profile names retain the existing FT-897 driver and its fixed two stop bits.

Command reference: [Yaesu FTX-1 Series CAT Operation Reference Manual](https://www.yaesu.com/Files/4CB893D7-1018-01AF-FA97E9E9AD48B50C/FTX-1_CAT_OM_ENG_2508-C.pdf).

### APF and automatic zero-beat (ZIN)

These controls are available for the FTX-1 MAIN receiver in CW/CWR mode:

| Method | Endpoint | Purpose |
|--------|----------|---------|
| GET | `/radio/apf` | Read APF on/off |
| POST | `/radio/apf` | Set APF with `{"Enabled":true}` or `false` |
| POST | `/radio/zin` | Trigger automatic CW zero-beat; no request body |

APF responses contain `{"ok":true,"audioPeakFilter":true}` (or `false`).
Toggling APF preserves the radio's APF width and center offset; neither is
changed by RigCommander. These values can be adjusted on the radio.

ZIN requires the radio to be receiving and can change its MAIN frequency.
It returns HTTP 202 with `{"ok":true,"triggered":true}`. This confirms command
submission, **not** successful zero-beating: the radio needs a suitable CW
signal, and its CAT interface exposes no completion or lock indication for ZIN.
Read `/radio/frequency` afterward to observe the frequency.

Unsupported radios, non-CW modes, or ZIN while transmitting return HTTP 400;
CAT communication failures return HTTP 503. Other radio drivers are unchanged.

## RF attenuator

The FTX-1, IC-9100 and IC-7410 support attenuator control:

| Method | Endpoint | Purpose |
|--------|----------|---------|
| GET | `/radio/att` | Read attenuator on/off |
| POST | `/radio/att` | Set attenuator with `{"Enabled":true}` or `{"Enabled":false}` |

Both return `{"ok":true,"attenuator":true}` (or `false`). POST sets and
reads back the setting in one connection, returning success only if it matches.
The Icom models use their fixed 20 dB attenuator (`11 20` on, `11 00` off);
the FTX-1 uses CAT `RA01;` / `RA00;` and reads `RA0;`.
Other settings are unchanged. Use GET `/radio/att` to read this state;
the existing `/radio/status` response is unchanged.

The FT-897 returns HTTP 400 with an explicit unsupported-control error without
opening the serial port. Communication failures, invalid replies, and settings
that fail readback verification return HTTP 503.

---

# API Summary

## General

| Method | Endpoint | Purpose |
|------:|----------|--------|
| GET | `/health` | Health check |

---

## Radio Control (IC‑9100)

| Method | Endpoint | Purpose |
|------:|----------|--------|
| GET | `/radio/frequency` | Read current frequency |
| GET | `/radio/mode` | Read current mode |
| GET | `/radio/status` | Read full radio state |
| POST | `/radio/status` | Set frequency and/or mode |
| GET | `/radio/att` | Read attenuator (FTX-1, IC-9100, IC-7410) |
| POST | `/radio/att` | Turn attenuator on/off (FTX-1, IC-9100, IC-7410) |

---

## CW Keyer (WinKeyer 3)

| Method | Endpoint | Purpose |
|------:|----------|--------|
| GET | `/winkeyer/status` | Keyer status |
| POST | `/winkeyer/wpm` | Set persistent CW speed |
| POST | `/winkeyer/send` | Send CW text/script |

---

# Health Check

```
curl http://localhost:5000/health
```

Response

```json
{ "ok": true }
```

---

# WinKeyer Send Examples

Basic send:

```
curl -X POST http://localhost:5000/winkeyer/send -H "Content-Type: application/json" -d "{"Text":"CQ CQ DE AF0E K"}"
```

Set speed and send:

```
curl -X POST http://localhost:5000/winkeyer/send -H "Content-Type: application/json" -d "{"Text":"CQ CQ DE AF0E K","Wpm":20}"
```

Repeat message:

```
curl -X POST http://localhost:5000/winkeyer/send -H "Content-Type: application/json" -d "{"Text":"CQ CQ DE AF0E K","Repeat":3}"
```

Repeat with delay:

```
curl -X POST http://localhost:5000/winkeyer/send -H "Content-Type: application/json" -d "{"Text":"CQ CQ DE AF0E K","Repeat":3,"RepeatDelaySeconds":5}"
```

---

# Embedded WinKeyer Commands

| Command | Description |
|-------|-------------|
| `/Snn` | Temporary speed change |
| `/Wnn` | Wait nn seconds |
| `/Knn` | Key down nn seconds |
| `/Rxy` | Send prosign |
| `/X` | Cancel buffered speed |

Examples

```
CQ CQ /S25 DE AF0E
```

```
TU /RAR
```

```
CQ CQ /W05 DE AF0E
```

---

# Notes

- Frequency values are expressed in **Hz**
- Radio filter values represent **filter slots**
- WinKeyer uses **host mode**
- `/Snn` affects only the current message
- `"Wpm"` in `/winkeyer/send` sets persistent speed
- If radio is in split mode, the first WK send command will be ignored, returning the split flag
