# virtual-joystick-receiver

Turns the two joysticks of the `virtual-joystick-android` demo app into the two
sticks of a virtual Xbox 360 controller on Windows.

## Setup (once)
1. Install the ViGEmBus driver (asks for administrator rights):
   ```
   winget install ViGEm.ViGEmBus
   ```
   Its author has retired the project, so it gets no further updates.
2. Build the receiver:
   ```
   powershell -ExecutionPolicy Bypass -File build.ps1
   ```

## Use
1. Put the phone and the PC on the same Wi-Fi network.
2. Run `bin\Receiver.exe`. When Windows Firewall asks, allow it for the type of
   network you are on (public or private).
3. In the phone app, type the PC address the receiver shows and tap **Start**.

Check the controller by running `joy.cpl`. Press Ctrl+C in the receiver to quit.

`Receiver.exe --no-pad` shows the received values without creating a controller,
which needs no driver. `Receiver.exe 50000` listens on another port; the demo app
always sends to 45455.

## Limits
- Only the two sticks are sent. There are no buttons or triggers.
- The data is not encrypted or authenticated. While the receiver runs, anyone on
  the same network could move the virtual sticks, so use a network you trust.
