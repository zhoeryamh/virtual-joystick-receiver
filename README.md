# virtual-joystick-receiver

Turns the `virtual-joystick-android` demo app into a virtual Xbox 360 controller
on Windows, one for each phone, so up to four people can play together.

## Requirement: install ViGEmBus first
The receiver cannot create the controller without the ViGEmBus driver.

## Setup (once)
1. Install the ViGEmBus driver (asks for administrator rights). Run the installer
   attached to the release, or:
   ```
   winget install ViGEm.ViGEmBus
   ```
   Its author has retired the project, so it gets no further updates.
2. Download the zip from the release and unzip it, or build the receiver:
   ```
   powershell -ExecutionPolicy Bypass -File build.ps1
   ```

## Use over Wi-Fi
1. Put the phone and the PC on the same Wi-Fi network.
2. Run `id.my.hzed-group.virtual-joystick-receiver.exe` (in `bin\` if you built it). When Windows Firewall asks, allow it for the type of
   network you are on (public or private).
3. In the phone app, type the PC address the receiver shows and tap **Connect**.

## Use over a USB cable
This needs `adb.exe` from Android's
[platform-tools](https://developer.android.com/tools/releases/platform-tools). The receiver looks
for it next to itself (also in a `platform-tools` folder there), on the `PATH` and in the Android
SDK.

1. On the phone, turn on **USB debugging** in the developer options.
2. Plug the phone into the PC and allow debugging when the phone asks.
3. Run the receiver and wait for `USB: cable ready`.
4. In the phone app, tap **Wi-Fi** so that it shows **USB**, then tap **Connect**.

The receiver runs `adb reverse` by itself. adb leaves its server running after the receiver is
closed; `adb kill-server` stops it. USB debugging gives the PC wide access to the phone, so turn it
off when plugging into computers you do not trust.

## Up to four players
Every phone that connects gets its own controller, and the app shows which player
it is. For a party, Wi-Fi is the easy way: each friend installs the app, joins the
same network and types the PC address. USB cables work too, also mixed with
Wi-Fi, but each phone then needs USB debugging.

- Four is all that games using XInput tell apart. A real gamepad plugged into the
  PC takes one of the places, and the player numbers follow.
- A phone that drops out, or leaves the app, gets the same player back. Its
  controller stays plugged in until the receiver is closed, so the game does not
  see controllers come and go.
- When all four places are taken, a new phone takes over one whose phone has gone
  silent. With all four playing, it is told there is no free player.
- Restart the receiver to number the players afresh.

## Testing
Check the controller by running `joy.cpl`. Press Ctrl+C in the receiver to quit.

Running it with `--no-pad` shows the received values without creating a controller,
which needs no driver. A number such as `50000` makes it listen on another port; the demo app
always sends to 45455.

## Limits
- Sent: both sticks, the D-pad, A, B, X, Y, LB, RB, LT, RT, L3, R3, Back and Start.
- The LT and RT buttons are either released or fully pressed. Tilting the phone,
  when switched on in the app, presses the triggers partly.
- Vibration from the game is played by the phone's single motor. The app pulses it
  to imitate strength, so it feels different from a real controller.
- The app and the receiver should be from the same version. A newer app does not
  work with an older receiver.
- The data is not encrypted or authenticated. While the receiver runs, anyone on
  the same network could take a free player, so use a network you trust.
  Over USB nothing goes through the network, but the receiver still listens on it.
