# virtual-joystick-receiver

Turns Android phones into Xbox 360 controllers for a Windows PC, for up to four players. The phones
run **Virtual Joystick**, from
[virtual-joystick-android](https://github.com/zhoeryamh/virtual-joystick-android).

- [Features](#features)
- [Requirements](#requirements) and [setup](#setup)
- [Use over Wi-Fi](#use-over-wi-fi), [over a USB cable](#use-over-a-usb-cable), [with friends](#up-to-four-players)
- [Testing and options](#testing-and-options), [troubleshooting](#troubleshooting), [limits](#limits)
- [Credits](#credits)

## Features

- A virtual Xbox 360 controller for each phone, up to four, that games see as a real one
- Both sticks, the D-pad, A, B, X, Y, LB, RB, LT, RT, L3, R3, Back and Start
- Partial trigger presses from the app's tilt pedals, and stick movement from its tilt steering and
  gyro aim
- Vibration from the game sent back to the right phone
- Answers the app when it measures the delay
- Wi-Fi and USB, also mixed
- USB forwarding set up by itself when a phone is plugged in
- A phone that drops out gets the same player and controller back
- Everything a phone held is released if it goes silent
- A live view in the console of what the phones are sending

## Requirements

- 64-bit Windows with .NET Framework 4.8, which Windows 11 includes. Tested on Windows 11
- The **ViGEmBus driver**, without which the receiver cannot create a controller. Download it from
  the original repository,
  [nefarius/ViGEmBus](https://github.com/nefarius/ViGEmBus/releases/tag/v1.22.0). Its author has
  retired the project, so it gets no further updates
- One to four Android phones (Android 5.0 or later) with the app
- For Wi-Fi: the phones and the PC on the same network
- For USB only: `adb.exe` from Android's
  [platform-tools](https://developer.android.com/tools/releases/platform-tools), and USB debugging
  turned on in the phone

## Setup

Once on the PC:

1. Install the ViGEmBus driver (asks for administrator rights). Run
   `ViGEmBus_1.22.0_x64_x86_arm64.exe` from the
   [page above](https://github.com/nefarius/ViGEmBus/releases/tag/v1.22.0), or:
   ```
   winget install ViGEm.ViGEmBus
   ```
2. Download the receiver zip from the
   [latest release](https://github.com/zhoeryamh/virtual-joystick-receiver/releases/latest) and
   unzip it, keeping the files together. Or [build it](#building-from-source).

Once on each phone:

3. Install the APK from the app's
   [latest release](https://github.com/zhoeryamh/virtual-joystick-android/releases/latest).

The app and the receiver should have the same version number.

## Use over Wi-Fi

1. Put the phone and the PC on the same network.
2. Run `id.my.hzed-group.virtual-joystick-receiver.exe` (in `bin\` if you built it). The file is
   not code-signed, so Windows may warn about an unknown publisher. When Windows Firewall asks,
   allow it for the type of network you are on (public or private).
3. In the phone app, type the PC address the receiver shows and tap **Connect**.

Press Ctrl+C in the receiver to quit.

## Use over a USB cable

The receiver looks for `adb.exe` next to itself (also in a `platform-tools` folder there), on the
`PATH` and in the Android SDK.

1. On the phone, turn on **USB debugging** in the developer options.
2. Plug the phone into the PC and allow debugging when the phone asks.
3. Run the receiver and wait for `USB: cable ready`.
4. In the phone app, tap **Wi-Fi** so that it shows **USB**, then tap **Connect**.

The receiver runs `adb reverse` by itself. adb leaves its server running after the receiver is
closed; `adb kill-server` stops it. USB debugging gives the PC wide access to the phone, so turn it
off when plugging into computers you do not trust.

## Up to four players

Every phone that connects gets its own controller, and the app shows which player it is. For a
party, Wi-Fi is the easy way: each friend installs the app, joins the same network and types the PC
address. USB cables work too, but each phone then needs USB debugging.

- Four is all that games using XInput tell apart. A real gamepad plugged into the PC takes one of
  the places, and the player numbers follow.
- A phone that drops out, or leaves the app, gets the same player back. Its controller stays
  plugged in until the receiver is closed, so the game does not see controllers come and go.
- When all four places are taken, a new phone takes over one whose phone has gone silent. With all
  four playing, it is told there is no free player.
- Restart the receiver to number the players afresh.

## Testing and options

Check the controllers by running `joy.cpl`.

| Option | Effect |
|---|---|
| `--no-pad` | Shows what is received without creating controllers, so needs no driver |
| a number, such as `50000` | Listens on another port. The app always uses 45455, so only phones on USB can connect then |

## Troubleshooting

| You see | Try |
|---|---|
| `Could not create the virtual controller` | Install the ViGEmBus driver |
| `Cannot listen on port` | Close the other receiver, or whatever else uses the port |
| The app's lights blink yellow, then red, on Wi-Fi (`No answer from ...` in its settings) | Check the address and that both are on the same network. Allow the receiver in Windows Firewall. Guest networks often keep devices apart |
| The app's lights blink yellow, then red, over USB (`No answer from the PC` in its settings) | Wait for `USB: cable ready`. Check the cable and USB debugging |
| `USB: allow USB debugging on the phone` | Accept the question on the phone |
| `adb.exe was not found` | Put platform-tools in one of the places listed above |
| The app's lights blink red, `No free player, 4 at most` in its settings | Restart the receiver, or have a player disconnect |

## Building from source

Nothing to install: the script uses the C# compiler included in Windows.

```
powershell -ExecutionPolicy Bypass -File build.ps1
```

The first run downloads the ViGEm client library from nuget.org, checks it against a known
checksum, and puts the receiver in `bin\`.

## Limits

- The LT and RT buttons are either released or fully pressed. Tilting the phone, when switched on
  in the app, presses the triggers partly.
- Vibration is played by the phone's single motor, so it feels different from a real controller.
- A newer app does not work with an older receiver.
- The data is not encrypted or authenticated. While the receiver runs, anyone on the same network
  could take a free player, so use a network you trust. USB input does not go through the network,
  but the receiver still listens on it.

## Credits

| Project | Used for | By | License |
|---|---|---|---|
| [virtual-joystick-android](https://github.com/controlwear/virtual-joystick-android) | The joystick library in the phone app | Damien Brun and contributors | Apache 2.0 |
| [ViGEmBus](https://github.com/nefarius/ViGEmBus) | The driver that creates the controllers | Nefarius Software Solutions e.U. | BSD 3-Clause |
| [ViGEm.NET](https://github.com/nefarius/ViGEm.NET) client 1.21.256 | Talking to the driver, included in the release | Benjamin Höglinger-Stelzer | MIT |
| [Android platform-tools](https://developer.android.com/tools/releases/platform-tools) (`adb`) | The USB connection, not included | Google | See its download page |
| .NET Framework and its C# compiler | Running and building, part of Windows | Microsoft | Part of Windows |

The phone app is in a
[fork](https://github.com/zhoeryamh/virtual-joystick-android#credits) of the original library.
