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
`RigCommander:ActiveProfile` to `FTX-1` to select it. Its configuration uses the
verified **Enhanced COM Port (CAT-1)** settings below; adjust them for your radio:

```json
{
  "Name": "FTX-1",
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
