// Receives the joysticks and buttons of the Android demo, over UDP on Wi-Fi or over TCP through a
// USB cable (see UsbForwarding.cs), and feeds them to virtual Xbox 360 controllers through the
// ViGEmBus driver, one for each phone, up to four.
//
// Packet (ASCII): "VJ3 <sequence> <leftAngle> <leftStrength> <rightAngle> <rightStrength> <buttons>
// <leftTrigger> <rightTrigger> <id>"
// Angle is 0-360 counter-clockwise (0 = right, 90 = up), strength is 0-100.
// Buttons is a bit mask, one bit for each entry of ButtonNames, the first being bit 0.
// The triggers are 0-255, a pressed LT or RT button makes them 255.
// The id is chosen once by each phone, so that it gets its player back. Older apps leave it out,
// their address is used instead.
// "VJQ <number>", sent by a phone measuring the delay, and answered at once
//
// Sent back to the phone:
// "VJR <largeMotor> <smallMotor>", the vibration asked by the game, each from 0 to 255
// "VJP <player>", the player the phone is, 1 to 4, or 0 when all of them are taken
// "VJA <number>", the answer to "VJQ", with its number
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

    private const int MaxMessage = 96; // in bytes

    // Games tell no more controllers than this apart
    private const int MaxPlayers = 4;

    // A new controller is centered this long after being added
    private const int CenterDelayMs = 500;

    private const int MaxCables = 16; // USB connections

    private static volatile bool running = true;

    // Same order as the Key list in the phone app
    private static readonly string[] ButtonNames = { "A", "B", "X", "Y", "LB", "RB", "LT", "RT", "Back", "Start", "Up", "Down", "Left", "Right", "L3", "R3" };

    private const int LeftTriggerBit = 6;
    private const int RightTriggerBit = 7;

    private struct Message
    {
        public object From; // the address of the phone on Wi-Fi, the Cable over USB
        public byte[] Data;
    }

    private struct PadState
    {
        public short LeftX, LeftY, RightX, RightY;
        public int Buttons;
        public byte LeftTrigger, RightTrigger;
    }

    // A connection that came through a USB cable
    private sealed class Cable
    {
        public Socket Socket;
        public readonly List<byte> Line = new List<byte>(); // the message being received
        public bool Closed;

        public void Close()
        {
            Closed = true;
            Socket.Close();
        }
    }

    // A place in the game. Once taken, its controller stays until the receiver quits, so that the
    // game does not see controllers come and go when a phone drops out for a moment.
    private sealed class Player
    {
        public string Id; // of the phone holding this place, null before the first one
        public object Source; // where it sends from, null while it is silent
        public long LastSequence;
        public PadState State;
        public IXbox360Controller Pad; // null with --no-pad, and while it is being added
        public ViGEmClient Client;
        public volatile IXbox360Controller AddedPad; // handed over by the thread adding it
        public volatile string Error; // why it could not be added
        public bool Adding;
        public bool Announce;
        public Stopwatch Centering; // running until a new controller has been centered
        public readonly Stopwatch SinceLastPacket = new Stopwatch();
        public readonly Stopwatch SinceLastVibration = Stopwatch.StartNew();

        // Set by the game through the controller, on another thread
        private readonly object vibrationLock = new object();
        private byte largeMotor, smallMotor;
        private byte largePeak, smallPeak; // strongest since last sent, keeps very short ones
        private volatile bool vibrationChanged;

        public bool VibrationChanged { get { return vibrationChanged; } }

        public void SetVibration(byte large, byte small)
        {
            lock (vibrationLock)
            {
                largeMotor = large;
                smallMotor = small;
                largePeak = Math.Max(largePeak, large);
                smallPeak = Math.Max(smallPeak, small);
                vibrationChanged = true;
            }
        }

        public string TakeVibration()
        {
            lock (vibrationLock)
            {
                string message = "VJR " + largePeak + " " + smallPeak;
                // if it already went down again, the lower value follows right away
                vibrationChanged = largePeak != largeMotor || smallPeak != smallMotor;
                largePeak = largeMotor;
                smallPeak = smallMotor;
                return message;
            }
        }
    }

    private static readonly List<Player> players = new List<Player>();
    private static int playerLimit = MaxPlayers; // lower if a controller cannot be added
    private static bool noPad;

    private static int Main(string[] args)
    {
        int port = DefaultPort;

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

        // the first controller is there before any phone, for games already open
        Player first = new Player { Adding = !noPad };
        players.Add(first);
        if (!noPad) PlugIn(first);
        if (first.Error != null)
        {
            Console.WriteLine("Could not create the virtual controller: " + first.Error);
            Console.WriteLine("Install the ViGEmBus driver, then start the receiver again:");
            Console.WriteLine("  winget install ViGEm.ViGEmBus");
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
                Listen(udp, cable);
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
            foreach (Player player in players)
            {
                IXbox360Controller pad = player.Pad ?? player.AddedPad;
                if (pad != null) pad.Disconnect();
                if (player.Client != null) player.Client.Dispose();
            }
        }

        return 0;
    }

    private static void Listen(UdpClient udp, TcpListener listener)
    {
        List<Cable> cables = new List<Cable>();
        List<Message> messages = new List<Message>();
        Stopwatch sinceLastPrint = Stopwatch.StartNew();

        while (running)
        {
            foreach (Player player in players.ToArray()) // a failed one is removed
            {
                Update(udp, player);
            }

            // a closed USB connection gives up its player at once
            foreach (Player player in players)
            {
                Cable closed = player.Source as Cable;
                if (closed != null && closed.Closed) Release(player);
            }
            cables.RemoveAll(delegate(Cable c) { return c.Closed; });

            List<Socket> ready = new List<Socket> { udp.Client, listener.Server };
            foreach (Cable cable in cables) ready.Add(cable.Socket);
            Socket.Select(ready, null, null, 50000); // in microseconds

            messages.Clear();
            if (ready.Contains(udp.Client)) ReadWifi(udp, messages);
            foreach (Cable cable in cables)
            {
                if (ready.Contains(cable.Socket) && !ReadCable(cable, messages)) cable.Close();
            }
            if (ready.Contains(listener.Server)) Accept(listener, cables);

            bool received = false;
            foreach (Message message in messages)
            {
                received |= Handle(udp, message);
            }

            if (received && sinceLastPrint.ElapsedMilliseconds >= 100)
            {
                sinceLastPrint.Restart();
                PrintStatus();
            }
        }

        foreach (Cable cable in cables) cable.Close();
        Console.WriteLine();
    }

    // What a player needs whether or not its phone sent something
    private static void Update(UdpClient udp, Player player)
    {
        if (player.Error != null)
        {
            Console.WriteLine();
            Console.WriteLine("Could not add a controller: " + player.Error);
            players.Remove(player);
            playerLimit = players.Count; // do not try again with every packet
            return;
        }

        if (player.AddedPad != null)
        {
            player.Pad = player.AddedPad;
            player.AddedPad = null;
            player.Adding = false;
            player.Centering = Stopwatch.StartNew();
        }

        if (player.Centering != null && player.Centering.ElapsedMilliseconds >= CenterDelayMs)
        {
            player.Centering = null;
            Center(player);
        }

        if (player.Source == null) return;

        if (player.SinceLastPacket.ElapsedMilliseconds > TimeoutMs)
        {
            Release(player);
            return;
        }

        // the number is known for certain once Windows has added the controller
        bool ready = !player.Adding && player.Centering == null;
        if (player.Announce && ready)
        {
            player.Announce = false;
            Console.WriteLine();
            Console.WriteLine("Player " + Number(player) + " is on " + Name(player.Source));
        }

        if (player.VibrationChanged || player.SinceLastVibration.ElapsedMilliseconds >= VibrationRepeatMs)
        {
            player.SinceLastVibration.Restart();
            Send(udp, player.Source, player.TakeVibration());
            if (ready) Send(udp, player.Source, "VJP " + Number(player));
        }
    }

    // Returns false if the message was not used
    private static bool Handle(UdpClient udp, Message message)
    {
        long number;
        if (TryParsePing(message.Data, out number))
        {
            // only to the phones playing
            if (players.Exists(delegate(Player p) { return message.From.Equals(p.Source); }))
            {
                Send(udp, message.From, "VJA " + number);
            }
            return false;
        }

        long sequence;
        PadState state;
        string id;
        if (!TryParse(message.Data, out sequence, out state, out id)) return false;

        Player player = players.Find(delegate(Player p) { return message.From.Equals(p.Source); });
        if (player == null)
        {
            player = Join(id ?? Name(message.From));
            if (player == null)
            {
                // answered a few times a second, often enough for the phone to keep showing it
                if (sequence % 10 == 0) Send(udp, message.From, "VJP 0");
                return false;
            }
            // also when a phone comes back from another port or connection
            player.Source = message.From;
            player.Announce = true;
        }
        else if (sequence <= player.LastSequence)
        {
            return false;
        }

        player.LastSequence = sequence;
        player.SinceLastPacket.Restart();
        player.State = state;
        Apply(player.Pad, state);
        return true;
    }

    // The player of this phone, a new one while there is room, or null if all are taken
    private static Player Join(string id)
    {
        Player player = players.Find(delegate(Player p) { return p.Id == id; });
        if (player == null) player = players.Find(delegate(Player p) { return p.Id == null; });

        if (player == null && players.Count < playerLimit) player = AddPlayer();

        if (player == null)
        {
            // the phone silent for the longest gives up its place
            foreach (Player other in players)
            {
                if (other.Source == null &&
                    (player == null || other.SinceLastPacket.Elapsed > player.SinceLastPacket.Elapsed))
                {
                    player = other;
                }
            }
        }

        if (player != null) player.Id = id;
        return player;
    }

    private static Player AddPlayer()
    {
        Player player = new Player { Adding = !noPad };
        players.Add(player);
        if (!noPad)
        {
            // it takes long enough to make the other players time out, so it has its own thread
            Thread thread = new Thread(delegate() { PlugIn(player); });
            thread.IsBackground = true;
            thread.Start();
        }
        return player;
    }

    // Adds the controller of a player. Each has its own client, none is shared between threads.
    private static void PlugIn(Player player)
    {
        ViGEmClient client = null;
        try
        {
            client = new ViGEmClient();
            IXbox360Controller pad = client.CreateXbox360Controller();
            pad.FeedbackReceived += delegate(object sender, Xbox360FeedbackReceivedEventArgs e)
            {
                player.SetVibration(e.LargeMotor, e.SmallMotor);
            };
            pad.Connect();
            pad.AutoSubmitReport = false;
            player.Client = client;
            player.AddedPad = pad;
        }
        catch (Exception e)
        {
            if (client != null) client.Dispose();
            player.Error = e.GetType().Name;
        }
    }

    // The player number the game gives to the controller, which may differ from the order of
    // joining when a real gamepad is plugged in
    private static int Number(Player player)
    {
        if (player.Pad != null)
        {
            try
            {
                return player.Pad.UserIndex + 1;
            }
            catch (Exception)
            {
                // Windows has not reported it yet
            }
        }
        return players.IndexOf(player) + 1;
    }

    private static string Name(object source)
    {
        return source is Cable ? "USB" : ((IPEndPoint)source).Address.ToString();
    }

    private static void Release(Player player)
    {
        player.Source = null;
        player.State = new PadState();
        Apply(player.Pad, player.State);
        Console.WriteLine();
        Console.WriteLine("Player " + Number(player) + " stopped sending, controller released.");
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
            // ConnectionReset: Windows reports that a phone no longer takes our packets
            if (e.SocketErrorCode != SocketError.ConnectionReset) throw;
        }
    }

    private static void Accept(TcpListener listener, List<Cable> cables)
    {
        Socket socket = listener.AcceptSocket();
        if (cables.Count >= MaxCables)
        {
            socket.Close();
            return;
        }
        socket.NoDelay = true;
        socket.SendTimeout = 500;
        cables.Add(new Cable { Socket = socket });
    }

    // Returns false when the connection is over
    private static bool ReadCable(Cable cable, List<Message> messages)
    {
        byte[] buffer = new byte[512];
        int count;
        try
        {
            count = cable.Socket.Receive(buffer);
        }
        catch (SocketException)
        {
            return false;
        }

        for (int i = 0; i < count; i++)
        {
            if (buffer[i] == '\n')
            {
                messages.Add(new Message { From = cable, Data = cable.Line.ToArray() });
                cable.Line.Clear();
            }
            else if (cable.Line.Count <= MaxMessage) // longer ones are kept too long, to be refused
            {
                cable.Line.Add(buffer[i]);
            }
        }
        return count > 0;
    }

    private static void Send(UdpClient udp, object phone, string message)
    {
        Cable cable = phone as Cable;
        if (cable == null)
        {
            byte[] data = Encoding.ASCII.GetBytes(message);
            udp.Send(data, data.Length, (IPEndPoint)phone);
        }
        else if (!cable.Closed)
        {
            try
            {
                cable.Socket.Send(Encoding.ASCII.GetBytes(message + "\n"));
            }
            catch (SocketException)
            {
                cable.Close();
            }
        }
    }

    // One line, rewritten in place
    private static void PrintStatus()
    {
        List<Player> sending = players.FindAll(delegate(Player p) { return p.Source != null; });
        string line = "";
        if (sending.Count == 1)
        {
            PadState state = sending[0].State;
            line = string.Format("P{0}  L {1,6} {2,6}   R {3,6} {4,6}   LT {5,3} RT {6,3}   {7}",
                Number(sending[0]), state.LeftX, state.LeftY, state.RightX, state.RightY,
                state.LeftTrigger, state.RightTrigger, Pressed(state.Buttons));
        }
        else
        {
            // with more phones there is only room for what each of them is doing
            foreach (Player player in sending)
            {
                PadState state = player.State;
                bool moved = state.LeftX != 0 || state.LeftY != 0 || state.RightX != 0 || state.RightY != 0;
                string doing = (moved ? "stick " : "") + Pressed(state.Buttons);
                if (doing.Length > 14) doing = doing.Substring(0, 14);
                line += string.Format("P{0} {1,-14}  ", Number(player), doing);
            }
        }
        Console.Write("\r{0,-100}", line);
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

    private static bool TryParsePing(byte[] data, out long number)
    {
        number = 0;
        if (data.Length > MaxMessage) return false;

        string[] parts = Encoding.ASCII.GetString(data).Split(' ');
        return parts.Length == 2 && parts[0] == "VJQ" &&
            long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out number);
    }

    private static bool TryParse(byte[] data, out long sequence, out PadState state, out string id)
    {
        sequence = 0;
        state = new PadState();
        id = null;
        if (data.Length > MaxMessage) return false;

        string[] parts = Encoding.ASCII.GetString(data).Split(' ');
        if (parts.Length < 9 || parts.Length > 10 || parts[0] != "VJ3") return false;
        if (!long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out sequence)) return false;

        int[] values = new int[7];
        for (int i = 0; i < 7; i++)
        {
            if (!int.TryParse(parts[i + 2], NumberStyles.None, CultureInfo.InvariantCulture, out values[i])) return false;
        }

        if (parts.Length == 10)
        {
            if (parts[9].Length == 0 || parts[9].Length > 32) return false;
            id = "id " + parts[9]; // kept apart from the addresses used for older apps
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
    private static void Center(Player player)
    {
        PadState nudged = player.State;
        nudged.LeftX = (short)(nudged.LeftX == 0 ? 1 : 0);
        Apply(player.Pad, nudged);
        Apply(player.Pad, player.State);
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
