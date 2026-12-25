// Receives the two joysticks of the Android demo over UDP and feeds them to a
// virtual Xbox 360 controller through the ViGEmBus driver.
//
// Packet (ASCII): "VJ1 <sequence> <leftAngle> <leftStrength> <rightAngle> <rightStrength>"
// Angle is 0-360 counter-clockwise (0 = right, 90 = up), strength is 0-100.
//
// Built with the C# compiler included in Windows, so only C# 5 syntax is available.

using System;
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
    private const int DefaultPort = 45455;

    // With no packet for this long, both sticks are released
    private const int TimeoutMs = 300;

    private static volatile bool running = true;

    private struct Sticks
    {
        public short LeftX, LeftY, RightX, RightY;
    }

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
                Console.WriteLine("Usage: Receiver.exe [port] [--no-pad]");
                return 2;
            }
        }

        ViGEmClient client = null;
        IXbox360Controller pad = null;
        try
        {
            if (!noPad)
            {
                client = new ViGEmClient();
                pad = client.CreateXbox360Controller();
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

        try
        {
            using (UdpClient udp = new UdpClient(port))
            {
                udp.Client.ReceiveTimeout = 50;
                PrintAddresses(port);
                if (noPad) Console.WriteLine("Test mode: no virtual controller, values are only shown.");
                Listen(udp, pad);
            }
        }
        catch (SocketException e)
        {
            Console.WriteLine("Cannot listen on UDP port " + port + ": " + e.Message);
            return 1;
        }
        finally
        {
            if (pad != null) pad.Disconnect();
            if (client != null) client.Dispose();
        }

        return 0;
    }

    private static void Listen(UdpClient udp, IXbox360Controller pad)
    {
        IPEndPoint owner = null; // the phone in control, others are ignored until it goes quiet
        long lastSequence = 0;
        Stopwatch sinceLastPacket = new Stopwatch();
        Stopwatch sinceLastPrint = Stopwatch.StartNew();

        while (running)
        {
            if (owner != null && sinceLastPacket.ElapsedMilliseconds > TimeoutMs)
            {
                owner = null;
                Apply(pad, new Sticks());
                Console.WriteLine();
                Console.WriteLine("Phone stopped sending, sticks released.");
            }

            IPEndPoint from = new IPEndPoint(IPAddress.Any, 0);
            byte[] data;
            try
            {
                data = udp.Receive(ref from);
            }
            catch (SocketException e)
            {
                if (e.SocketErrorCode == SocketError.TimedOut) continue;
                throw;
            }

            long sequence;
            Sticks sticks;
            if (!TryParse(data, out sequence, out sticks)) continue;

            if (owner == null)
            {
                owner = from;
                Console.WriteLine("Receiving from " + from.Address);
            }
            else if (!from.Equals(owner) || sequence <= lastSequence)
            {
                continue;
            }

            lastSequence = sequence;
            sinceLastPacket.Restart();
            Apply(pad, sticks);

            if (sinceLastPrint.ElapsedMilliseconds >= 100)
            {
                sinceLastPrint.Restart();
                Console.Write("\rL {0,6} {1,6}   R {2,6} {3,6}   ",
                    sticks.LeftX, sticks.LeftY, sticks.RightX, sticks.RightY);
            }
        }

        Console.WriteLine();
    }

    private static bool TryParse(byte[] data, out long sequence, out Sticks sticks)
    {
        sequence = 0;
        sticks = new Sticks();
        if (data.Length > 64) return false;

        string[] parts = Encoding.ASCII.GetString(data).Split(' ');
        if (parts.Length != 6 || parts[0] != "VJ1") return false;
        if (!long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out sequence)) return false;

        int[] values = new int[4];
        for (int i = 0; i < 4; i++)
        {
            if (!int.TryParse(parts[i + 2], NumberStyles.None, CultureInfo.InvariantCulture, out values[i])) return false;
        }

        ToAxes(values[0], values[1], out sticks.LeftX, out sticks.LeftY);
        ToAxes(values[2], values[3], out sticks.RightX, out sticks.RightY);
        return true;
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
        Apply(pad, new Sticks { LeftX = 1 });
        Apply(pad, new Sticks());
    }

    private static void Apply(IXbox360Controller pad, Sticks sticks)
    {
        if (pad == null) return;
        pad.SetAxisValue(Xbox360Axis.LeftThumbX, sticks.LeftX);
        pad.SetAxisValue(Xbox360Axis.LeftThumbY, sticks.LeftY);
        pad.SetAxisValue(Xbox360Axis.RightThumbX, sticks.RightX);
        pad.SetAxisValue(Xbox360Axis.RightThumbY, sticks.RightY);
        pad.SubmitReport();
    }

    private static void PrintAddresses(int port)
    {
        Console.WriteLine("Listening on UDP port " + port + ". Press Ctrl+C to quit.");
        Console.WriteLine("Type one of these addresses into the phone app:");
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
