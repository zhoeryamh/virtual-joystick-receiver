// Receives the joysticks and buttons of the Android demo, over UDP on Wi-Fi or over TCP through a
// USB cable (see UsbForwarding.cs), and feeds them to a virtual Xbox 360 controller through the
// ViGEmBus driver.
//
// Packet (ASCII): "VJ3 <sequence> <leftAngle> <leftStrength> <rightAngle> <rightStrength> <buttons>
// <leftTrigger> <rightTrigger>"
// Angle is 0-360 counter-clockwise (0 = right, 90 = up), strength is 0-100.
// Buttons is a bit mask, one bit for each entry of ButtonNames, the first being bit 0.
// The triggers are 0-255, a pressed LT or RT button makes them 255.
//
// The vibration asked by the game is sent back to the phone: "VJR <largeMotor> <smallMotor>",
// each from 0 to 255.
//
// Over USB the messages are the same, each ending with a new line.
//
// Built with the C# compiler included in Windows, so only C# 5 syntax is available.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;

internal static class Receiver
{
    private const int DefaultPort = 45455; // the phone app always uses this one

    // With no packet for this long, everything is released
    private const int TimeoutMs = 300;

    // The vibration is repeated this often, the phone stops vibrating if it hears nothing
    private const int VibrationRepeatMs = 100;

    private const int MaxMessage = 64; // in bytes

    private static volatile bool running = true;

    // Same order as the Key list in the phone app
    private static readonly string[] ButtonNames = { "A", "B", "X", "Y", "LB", "RB", "LT", "RT", "Back", "Start", "Up", "Down", "Left", "Right", "L3", "R3" };

    private const int LeftTriggerBit = 6;
    private const int RightTriggerBit = 7;

    private struct Message
    {
        public object From; // the address of the phone on Wi-Fi, the connection over USB
        public byte[] Data;
    }

    private struct PadState
    {
        public short LeftX, LeftY, RightX, RightY;
        public int Buttons;
        public byte LeftTrigger, RightTrigger;
    }

    // Set by the game through the controller, on another thread
    private static readonly object vibrationLock = new object();
    private static byte largeMotor, smallMotor;
    private static byte largePeak, smallPeak; // strongest since last sent, keeps very short ones
    private static bool vibrationChanged;

    private static int Main(string[] args)
    {
        int port = DefaultPort;
        bool noPad = false;

        foreach (string arg in args)
        {
            if (arg == "--no-pad")
            {
                noPad = true;
            }
            else if (!int.TryParse(arg, out port) || port < 1 || port > 65535)
            {
                Console.WriteLine("Usage: id.my.hzed-group.virtual-joystick-receiver.exe [port] [--no-pad]");
                return 2;
            }
        }

        // there is no console window to name when the output goes to a file
        if (!Console.IsOutputRedirected) Console.Title = "Virtual Joystick Receiver";

        ViGEmClient client = null;
        IXbox360Controller pad = null;
        try
        {
            if (!noPad)
            {
                client = new ViGEmClient();
                pad = client.CreateXbox360Controller();
                pad.FeedbackReceived += OnVibration;
                pad.Connect();
                pad.AutoSubmitReport = false;
                Center(pad);
            }
        }
        catch (Exception e)
        {
            Console.WriteLine("Could not create the virtual controller: " + e.GetType().Name);
            Console.WriteLine("Install the ViGEmBus driver, then start the receiver again:");
            Console.WriteLine("  winget install ViGEm.ViGEmBus");
            if (client != null) client.Dispose();
            return 1;
        }

        Console.CancelKeyPress += delegate(object sender, ConsoleCancelEventArgs e)
        {
            e.Cancel = true;
            running = false;
        };

        // only reachable from this PC, which is where adb delivers the USB connection
        TcpListener cable = new TcpListener(IPAddress.Loopback, port);
        try
        {
            using (UdpClient udp = new UdpClient(port))
            {
                cable.Start();
                PrintAddresses(port);
                if (noPad) Console.WriteLine("Test mode: no virtual controller, values are only shown.");
                UsbForwarding.Start(DefaultPort, port);
                Listen(udp, cable, pad);
            }
        }
        catch (SocketException e)
        {
            Console.WriteLine("Cannot listen on port " + port + ": " + e.Message);
            return 1;
        }
        finally
        {
            cable.Stop();
            if (pad != null) pad.Disconnect();
            if (client != null) client.Dispose();
        }

        return 0;
    }

    private static void Listen(UdpClient udp, TcpListener cable, IXbox360Controller pad)
    {
        object owner = null; // the phone in control, others are ignored until it goes quiet
        Socket usb = null;
        List<byte> usbLine = new List<byte>(); // the message being received over USB
        List<Message> messages = new List<Message>();
        long lastSequence = 0;
        Stopwatch sinceLastPacket = new Stopwatch();
        Stopwatch sinceLastPrint = Stopwatch.StartNew();
        Stopwatch sinceLastVibration = Stopwatch.StartNew();

        while (running)
        {
            if (owner != null && sinceLastPacket.ElapsedMilliseconds > TimeoutMs)
            {
                owner = null;
                Release(pad);
            }

            if (owner != null && (vibrationChanged || sinceLastVibration.ElapsedMilliseconds >= VibrationRepeatMs))
            {
                sinceLastVibration.Restart();
                if (!SendVibration(udp, owner))
                {
                    usb.Close(); // the next round releases the controller
                    usb = null;
                }
            }

            List<Socket> ready = new List<Socket> { udp.Client, cable.Server };
            if (usb != null) ready.Add(usb);
            Socket.Select(ready, null, null, 50000); // in microseconds

            messages.Clear();
            foreach (Socket socket in ready)
            {
                if (socket == udp.Client)
                {
                    ReadWifi(udp, messages);
                }
                else if (socket == cable.Server)
                {
                    // a new connection replaces the old one, the app has reconnected
                    if (usb != null) usb.Close();
                    usb = cable.AcceptSocket();
                    usb.NoDelay = true;
                    usb.SendTimeout = 500;
                    usbLine.Clear();
                }
                else if (socket == usb && !ReadCable(usb, usbLine, messages))
                {
                    usb.Close();
                    usb = null;
                }
            }

            // a closed USB connection gives up the control at once
            if (owner is Socket && owner != usb)
            {
                owner = null;
                Release(pad);
            }

            foreach (Message message in messages)
            {
                long sequence;
                PadState state;
                if (!TryParse(message.Data, out sequence, out state)) continue;

                if (owner == null)
                {
                    owner = message.From;
                    Console.WriteLine();
                    Console.WriteLine("Receiving from " +
                        (owner is Socket ? "the USB cable" : ((IPEndPoint)owner).Address.ToString()));
                }
                else if (!message.From.Equals(owner) || sequence <= lastSequence)
                {
                    continue;
                }

                lastSequence = sequence;
                sinceLastPacket.Restart();
                Apply(pad, state);

                if (sinceLastPrint.ElapsedMilliseconds >= 100)
                {
                    sinceLastPrint.Restart();
                    Console.Write("\rL {0,6} {1,6}   R {2,6} {3,6}   LT {4,3} RT {5,3}   {6,-36}",
                        state.LeftX, state.LeftY, state.RightX, state.RightY,
                        state.LeftTrigger, state.RightTrigger, Pressed(state.Buttons));
                }
            }
        }

        if (usb != null) usb.Close();
        Console.WriteLine();
    }

    private static void Release(IXbox360Controller pad)
    {
        Apply(pad, new PadState());
        Console.WriteLine();
        Console.WriteLine("Phone stopped sending, controller released.");
    }

    private static void ReadWifi(UdpClient udp, List<Message> messages)
    {
        IPEndPoint from = new IPEndPoint(IPAddress.Any, 0);
        try
        {
            byte[] data = udp.Receive(ref from);
            messages.Add(new Message { From = from, Data = data });
        }
        catch (SocketException e)
        {
            // ConnectionReset: Windows reports that the phone no longer takes our vibration packets
            if (e.SocketErrorCode != SocketError.ConnectionReset) throw;
        }
    }

    // Returns false when the connection is over
    private static bool ReadCable(Socket usb, List<byte> line, List<Message> messages)
    {
        byte[] buffer = new byte[512];
        int count;
        try
        {
            count = usb.Receive(buffer);
        }
        catch (SocketException)
        {
            return false;
        }

        for (int i = 0; i < count; i++)
        {
            if (buffer[i] == '\n')
            {
                messages.Add(new Message { From = usb, Data = line.ToArray() });
                line.Clear();
            }
            else if (line.Count <= MaxMessage) // longer ones are kept too long, to be refused
            {
                line.Add(buffer[i]);
            }
        }
        return count > 0;
    }

    private static void OnVibration(object sender, Xbox360FeedbackReceivedEventArgs e)
    {
        lock (vibrationLock)
        {
            largeMotor = e.LargeMotor;
            smallMotor = e.SmallMotor;
            largePeak = Math.Max(largePeak, largeMotor);
            smallPeak = Math.Max(smallPeak, smallMotor);
            vibrationChanged = true;
        }
    }

    // Returns false if the USB connection broke
    private static bool SendVibration(UdpClient udp, object phone)
    {
        string message;
        lock (vibrationLock)
        {
            message = "VJR " + largePeak + " " + smallPeak;
            // if it already went down again, the lower value follows right away
            vibrationChanged = largePeak != largeMotor || smallPeak != smallMotor;
            largePeak = largeMotor;
            smallPeak = smallMotor;
        }
        Socket usb = phone as Socket;
        if (usb == null)
        {
            byte[] data = Encoding.ASCII.GetBytes(message);
            udp.Send(data, data.Length, (IPEndPoint)phone);
            return true;
        }
        try
        {
            usb.Send(Encoding.ASCII.GetBytes(message + "\n"));
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private static string Pressed(int buttons)
    {
        StringBuilder names = new StringBuilder();
        for (int i = 0; i < ButtonNames.Length; i++)
        {
            if ((buttons & (1 << i)) != 0) names.Append(ButtonNames[i]).Append(' ');
        }
        return names.ToString();
    }

    private static bool TryParse(byte[] data, out long sequence, out PadState state)
    {
        sequence = 0;
        state = new PadState();
        if (data.Length > MaxMessage) return false;

        string[] parts = Encoding.ASCII.GetString(data).Split(' ');
        if (parts.Length != 9 || parts[0] != "VJ3") return false;
        if (!long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out sequence)) return false;

        int[] values = new int[7];
        for (int i = 0; i < 7; i++)
        {
            if (!int.TryParse(parts[i + 2], NumberStyles.None, CultureInfo.InvariantCulture, out values[i])) return false;
        }

        ToAxes(values[0], values[1], out state.LeftX, out state.LeftY);
        ToAxes(values[2], values[3], out state.RightX, out state.RightY);
        state.Buttons = values[4];
        state.LeftTrigger = Trigger(state.Buttons, LeftTriggerBit, values[5]);
        state.RightTrigger = Trigger(state.Buttons, RightTriggerBit, values[6]);
        return true;
    }

    // the button presses a trigger fully, whatever the analog value
    private static byte Trigger(int buttons, int bit, int analog)
    {
        return (buttons & (1 << bit)) != 0 ? byte.MaxValue : (byte)Math.Min(analog, byte.MaxValue);
    }

    private static void ToAxes(int angle, int strength, out short x, out short y)
    {
        double radians = (angle % 360) * Math.PI / 180;
        double length = Math.Min(strength, 100) / 100.0 * short.MaxValue;
        x = (short)Math.Round(Math.Cos(radians) * length);
        y = (short)Math.Round(Math.Sin(radians) * length); // XInput: positive Y is up
    }

    // A new controller reports random stick positions until its first change, and sending
    // zeros is not a change, so move one stick by a tiny step and back.
    private static void Center(IXbox360Controller pad)
    {
        Thread.Sleep(500); // give Windows time to finish adding the device
        Apply(pad, new PadState { LeftX = 1 });
        Apply(pad, new PadState());
    }

    private static void Apply(IXbox360Controller pad, PadState state)
    {
        if (pad == null) return;
        pad.SetAxisValue(Xbox360Axis.LeftThumbX, state.LeftX);
        pad.SetAxisValue(Xbox360Axis.LeftThumbY, state.LeftY);
        pad.SetAxisValue(Xbox360Axis.RightThumbX, state.RightX);
        pad.SetAxisValue(Xbox360Axis.RightThumbY, state.RightY);

        // in the order of ButtonNames, without the two triggers
        SetButton(pad, Xbox360Button.A, state, 0);
        SetButton(pad, Xbox360Button.B, state, 1);
        SetButton(pad, Xbox360Button.X, state, 2);
        SetButton(pad, Xbox360Button.Y, state, 3);
        SetButton(pad, Xbox360Button.LeftShoulder, state, 4);
        SetButton(pad, Xbox360Button.RightShoulder, state, 5);
        SetButton(pad, Xbox360Button.Back, state, 8);
        SetButton(pad, Xbox360Button.Start, state, 9);
        SetButton(pad, Xbox360Button.Up, state, 10);
        SetButton(pad, Xbox360Button.Down, state, 11);
        SetButton(pad, Xbox360Button.Left, state, 12);
        SetButton(pad, Xbox360Button.Right, state, 13);
        SetButton(pad, Xbox360Button.LeftThumb, state, 14);
        SetButton(pad, Xbox360Button.RightThumb, state, 15);

        pad.SetSliderValue(Xbox360Slider.LeftTrigger, state.LeftTrigger);
        pad.SetSliderValue(Xbox360Slider.RightTrigger, state.RightTrigger);

        pad.SubmitReport();
    }

    private static void SetButton(IXbox360Controller pad, Xbox360Button button, PadState state, int bit)
    {
        pad.SetButtonState(button, (state.Buttons & (1 << bit)) != 0);
    }

    private static void PrintAddresses(int port)
    {
        Console.WriteLine("Listening on port " + port + ". Press Ctrl+C to quit.");
        Console.WriteLine("On Wi-Fi, type one of these addresses into the phone app:");
        foreach (IPAddress address in Dns.GetHostAddresses(Dns.GetHostName()))
        {
            // 169.254.x.x addresses belong to adapters without a network
            if (address.AddressFamily == AddressFamily.InterNetwork && !address.ToString().StartsWith("169.254."))
            {
                Console.WriteLine("  " + address);
            }
        }
    }
}
