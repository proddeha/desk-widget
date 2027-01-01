# Desk Widget: ESP32 standing desk controller with a Windows widget

[![Latest release](https://img.shields.io/github/v/release/proddeha/desk-widget)](https://github.com/proddeha/desk-widget/releases/latest)
![Windows 10 and 11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4)
![ESP32](https://img.shields.io/badge/ESP32-Arduino-E7352C)
![.NET MAUI](https://img.shields.io/badge/.NET-MAUI-512BD4)
[![MIT license](https://img.shields.io/badge/license-MIT-green)](LICENSE)

**Raise and lower your sit-stand desk from your PC.** An ESP32 replaces the desk's control box, and a small widget next to the Windows clock gives you the height, up and down, a big stop button and named presets. It all runs on your own WiFi: no cloud, no account, no subscription.

![Windows widget and phone page for an ESP32 standing desk, with height, up and down arrows, stop button and presets](docs/widget.png)

## Why you might want it

- **Your desk's control box died, or never had memory.** An ESP32 and a motor driver take its place. [The wiring diagram](#wiring) and the code are all here.
- **You keep forgetting to stand up.** One click or one hotkey, and the desk moves while you keep working.
- **You want something you can change.** Readable Arduino code, a C# app and a plain HTTP API.

## Features

**Windows widget**
- Lives in the system tray: click the icon to open it, click anywhere else and it's gone. Nothing stays on top of your games or your work
- Optional always-visible bar, if you'd rather keep the height in sight
- Up to 20 named height presets
- Global hotkeys: `Ctrl+Alt+Shift+1` to `9` for presets, `Ctrl+Alt+Shift+0` to stop
- Arrows move the desk only while you hold them
- English and Greek
- Starts with Windows if you want it to. No installer and no .NET to install

**ESP32 firmware**
- Built-in web page in English and Greek, so any phone on your WiFi can control the desk without an app
- Physical up and down buttons and a 4-digit TM1637 height display
- Collision detection with adjustable sensitivity: stops and backs off
- Stall detection: stops if the motor is powered but the hall sensor sees no movement
- Motor duty-cycle limit of 2 minutes on, 18 minutes off
- Stops by itself if the connection drops while you hold a button
- Adjustable height limits, lock, cm or inches

## Quick start

### 1. Install the widget

1. Download [**DeskWidget-win-x64.zip**](https://github.com/proddeha/desk-widget/releases/latest/download/DeskWidget-win-x64.zip).
2. Unzip it somewhere permanent, such as `C:\Tools\DeskWidget`.
3. Run `DeskWidget.exe`. You need 64-bit Windows 11, or Windows 10 version 2004 or later.

The app is not code-signed, so Windows may show a warning the first time.

After that, look for the desk icon next to the clock. Windows usually puts new icons under the **^** arrow: drag it out if you want it always in reach. To have it ready after every restart, turn on **Start with Windows** in the gear menu.

The widget looks for the desk at `grafeio.local` (*grafeio* is Greek for desk). If it can't find it, open the gear menu and type the ESP32's IP address.

### 2. Build the controller

Follow [the wiring diagram](#wiring). If you only want to try the software first, a bare ESP32 on a USB cable is enough.

### 3. Flash the ESP32

1. In `desk_controller/`, copy `wifi_config.example.h` to `wifi_config.h` and fill in your 2.4 GHz WiFi. Git ignores that file.
2. In the Arduino IDE, install the **esp32** boards package (3.x) and the **TM1637** library by Avishay Orpaz.
3. Open `desk_controller.ino`, choose **ESP32 Dev Module** and upload.
4. If you see `Wrong boot mode detected`, hold the **BOOT** button while it says `Connecting...`.

If the ESP32 can't join your WiFi, it opens its own network called `Grafeio`, where you can enter the details from your phone.

> [!WARNING]
> Never connect USB and an external 5 V supply to the ESP32 at the same time. Once the controller is built, unplug the ESP32's 5V wire before you plug in USB.

### 4. Home the desk

Run a reset from the gear menu once the motor and hall sensor are connected. The desk goes all the way down to find its zero. Do this before you save any presets.

## Hardware

Designed for the **SONGMICS LSD026**, a single-motor desk with a two-channel hall sensor. Other desks with one brushed DC motor and the same kind of sensor should be adaptable: set the travel with `min` and `max`, and calibrate with `cal`.

### Wiring

![Wiring diagram: desk power supply, fuse, two bridge rectifiers, Cytron MD13S motor driver, LM2596 converter, ESP32, motor with hall sensor, two buttons and TM1637 display](docs/wiring.svg)

Click the diagram to see it full size.

**Parts**

| Part | Notes |
|---|---|
| ESP32 DevKitC | Any ESP32 Dev Module with the same pins |
| Cytron MD13S | Motor driver, 30 V at most |
| LM2596 module | Makes 5 V from the desk's power supply |
| 2 bridge rectifiers, 6 A | Used as diodes. They lower the voltage for the MD13S and protect against reversed polarity |
| Fuse holder with a 5 A fuse | In the positive wire, before everything else |
| TM1637 4-digit display | Shows the height and error codes |
| 2 momentary push buttons | Up and down |
| 2 resistors, 10 kΩ | Pull-ups for the hall sensor |
| Breadboard, jumper wires, multimeter | |
| The power and motor connectors from the old board | So you don't have to cut the desk's own cables |

**Before you power it up**

1. Work with the desk unplugged from the wall.
2. Check your own desk's power supply and motor plug with a multimeter. Other models can have a different voltage or pin order.
3. Set the LM2596 to 5.0–5.1 V while nothing is connected to its output.
4. Measure the hall outputs H1 and H2 before they touch the ESP32. They should stay near 0 V until you add the pull-ups to 3.3 V. If they put out 5 V by themselves, don't connect them: the ESP32's pins can't take it.
5. On many DevKitC boards the pin next to `5V` is `CMD`, not `GND`. Use a pin that is clearly marked `GND`.

**Pins**

| Part | ESP32 pin |
|---|---|
| Cytron MD13S motor driver, PWM | 25 |
| Cytron MD13S motor driver, DIR | 26 |
| Hall sensor H1 / H2 | 19 / 18 |
| Up / down button (to GND) | 32 / 33 |
| TM1637 display, CLK / DIO | 22 / 21 |
| Buzzer (optional) | 13 |

For setup and calibration, open the serial monitor at 115200 baud and type `help`.

## HTTP API

Anything that can open a URL can move the desk: a script, a macro pad or your home automation.

```
http://grafeio.local/api/c?c=goto&mm=1100
```

| Command | What it does |
|---|---|
| `c=ping` | Returns the status only |
| `c=goto&mm=1100` | Goes to a height in millimetres, within the limits |
| `c=hold&d=1` | Moves up, or down with `d=-1`. Repeat every 150 ms to keep moving |
| `c=stop` | Stops |
| `c=go&i=0` | Goes to one of the 4 presets stored on the ESP32 (0 to 3) |
| `c=save&i=0` | Stores the current height in that preset |
| `c=home` | Finds the zero by going all the way down |
| `c=lock` | Locks or unlocks movement |

Every call returns JSON with the height, limits, error code and whether the desk is moving.

## Project status

This is a new project, so here is exactly where it stands:

- The firmware runs on a real ESP32, and the widget connects to it over WiFi.
- Movement, stopping, homing and collisions have been tested in a simulation that runs the firmware code on a PC.
- **It has not driven a real desk yet.** The first build is in progress.
- The comments in the source code are in Greek.

## Safety

A standing desk can crush things. On first run, start with short moves and keep a hand on the power plug.

You are working with a motor strong enough to lift a desk, at your own risk. There is no PIN: anyone on your WiFi can move the desk, so don't expose the ESP32 to the internet.

## FAQ

**Will it work with my standing desk?**
If it has one brushed DC motor and a two-channel hall sensor, probably, with calibration. Desks with two motors need changes to the code.

**Where did the widget go?**
It hides when you click somewhere else. Click its icon next to the clock, or start `DeskWidget.exe` again. To keep a small bar on screen, turn on **Always-visible bar** in the gear menu.

**Does it need the internet?**
No. The PC and the ESP32 only need to be on the same network.

**Can I control the desk from my phone?**
Yes. Open `http://grafeio.local` in the phone's browser.

**Where are my presets stored?**
In `%LOCALAPPDATA%\DeskWidget` on each PC. Copy that folder to move them.

## Build from source

You need the .NET 10 SDK or later with the MAUI workload.

```
dotnet publish DeskWidget/Desk.Widget -c Release -f net10.0-windows10.0.19041.0 -o DeskWidget-win-x64
```

| Folder | Contents |
|---|---|
| `desk_controller/` | ESP32 firmware (Arduino) |
| `DeskWidget/Desk.Core/` | Desk communication and presets, shared code in C# |
| `DeskWidget/Desk.Widget/` | The Windows widget (.NET MAUI) |

## Contributing

Issues and pull requests are welcome, especially reports from other desk models and translations.

If this helps you, a ⭐ makes it easier for others with the same desk to find it.

## License

[MIT](LICENSE)
