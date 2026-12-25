// Keeps "adb reverse" set up on the phones plugged in, so that a connection made on the phone to
// its own port arrives at the receiver through the USB cable. Needs Android's adb.exe.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;

internal static class UsbForwarding
{
    private const int CheckMs = 2000;

    public static void Start(int phonePort, int pcPort)
    {
        string adb = FindAdb();
        if (adb == null)
        {
            Console.WriteLine("USB is not available, adb.exe was not found. Wi-Fi works without it.");
            return;
        }

        Thread thread = new Thread(delegate() { Watch(adb, "tcp:" + phonePort + " tcp:" + pcPort); });
        thread.IsBackground = true;
        thread.Start();
    }

    private static void Watch(string adb, string mapping)
    {
        string shown = null;
        try
        {
            while (true)
            {
                string message = Forward(adb, mapping);
                if (message != shown)
                {
                    shown = message;
                    if (message != null) Console.WriteLine(Environment.NewLine + message);
                }
                Thread.Sleep(CheckMs);
            }
        }
        catch (Win32Exception e)
        {
            Console.WriteLine(Environment.NewLine + "USB is not available, cannot run " + adb + ": " + e.Message);
        }
    }

    // Returns what to tell the user, null with no phone plugged in
    private static string Forward(string adb, string mapping)
    {
        StartServer(adb);

        int ready = 0;
        bool unauthorized = false;
        foreach (string line in (Run(adb, "devices") ?? "").Split('\n'))
        {
            string[] parts = line.Trim().Split('\t'); // serial, state
            if (parts.Length != 2) continue;

            if (parts[1] == "unauthorized")
            {
                unauthorized = true;
            }
            else if (parts[1] == "device")
            {
                string reverse = "-s \"" + parts[0] + "\" reverse ";
                if (IsForwarded(Run(adb, reverse + "--list"), mapping) || Run(adb, reverse + mapping) != null)
                {
                    ready++;
                }
            }
        }

        if (unauthorized) return "USB: allow USB debugging on the phone.";
        if (ready == 0) return null;
        return (ready == 1 ? "USB: cable ready" : "USB: " + ready + " cables ready") +
            ", choose USB in the phone app and tap Connect.";
    }

    private static bool IsForwarded(string list, string mapping)
    {
        foreach (string line in (list ?? "").Split('\n'))
        {
            if (line.Trim().EndsWith(mapping, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    // adb leaves a server running in the background. Started through the shell, it inherits
    // nothing from the receiver: neither the network port nor the pipes used by Run.
    private static void StartServer(string adb)
    {
        ProcessStartInfo info = new ProcessStartInfo(adb, "start-server");
        info.UseShellExecute = true;
        info.WindowStyle = ProcessWindowStyle.Hidden;
        using (Process process = Process.Start(info))
        {
            process.WaitForExit(15000);
        }
    }

    // Returns the output of the command, null if it failed
    private static string Run(string adb, string arguments)
    {
        ProcessStartInfo info = new ProcessStartInfo(adb, arguments);
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        using (Process process = Process.Start(info))
        {
            process.BeginErrorReadLine(); // drained, or a long error message would block adb
            string output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return process.ExitCode == 0 ? output : null;
        }
    }

    // Next to the receiver, then on the PATH, then where the Android SDK usually is
    private static string FindAdb()
    {
        string here = AppDomain.CurrentDomain.BaseDirectory;
        List<string> folders = new List<string> { here, Path.Combine(here, "platform-tools") };
        folders.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'));

        string[] sdks =
        {
            Environment.GetEnvironmentVariable("ANDROID_HOME"),
            Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android", "Sdk")
        };
        foreach (string sdk in sdks)
        {
            if (!string.IsNullOrEmpty(sdk)) folders.Add(sdk.TrimEnd('\\') + "\\platform-tools");
        }

        foreach (string folder in folders)
        {
            // joined by hand, Path.Combine throws on the odd characters a PATH entry may hold
            string adb = folder.Trim().Trim('"').TrimEnd('\\') + "\\adb.exe";
            if (adb.Length > 3 && adb[1] == ':' && File.Exists(adb)) return adb;
        }
        return null;
    }
}
