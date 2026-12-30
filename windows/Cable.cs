using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using NAudio.CoreAudioApi;

namespace HeyClaude;

/// <summary>VB-CABLE, and the devices that aren't it.</summary>
static class Cable
{
    public const string Credit = "This uses VB-CABLE by VB-Audio (www.vb-cable.com). VB-CABLE is a donationware, all participations are welcome.";
    const string Pack = "vbcable.zip";

    static bool Is(MMDevice d) => d.FriendlyName.Contains("VB-Audio Virtual Cable", StringComparison.OrdinalIgnoreCase);

    public static MMDevice? Find(MMDeviceEnumerator devices, DataFlow flow) =>
        devices.EnumerateAudioEndPoints(flow, DeviceState.Active).Where(Is)
            // The cable also has an entrance with 16 channels.
            .OrderBy(d => d.FriendlyName.Contains("16")).FirstOrDefault();

    /// <summary>The default device, or if that is the cable, another one.</summary>
    public static MMDevice? Real(MMDeviceEnumerator devices, DataFlow flow)
    {
        if (devices.HasDefaultAudioEndpoint(flow, Role.Console))
        {
            MMDevice usual = devices.GetDefaultAudioEndpoint(flow, Role.Console);
            // The computer that tests the build has no other device.
            if (!Is(usual) || ClaudeApp.Testing) return usual;
            usual.Dispose();
        }
        return devices.EnumerateAudioEndPoints(flow, DeviceState.Active).FirstOrDefault(d => !Is(d));
    }

    /// <summary>Whether this app is recording from the cable right now.</summary>
    public static bool HeardBy(string app)
    {
        using var devices = new MMDeviceEnumerator();
        using MMDevice? cable = Find(devices, DataFlow.Capture);
        if (cable == null) return false;
        SessionCollection all = cable.AudioSessionManager.Sessions;
        for (int i = 0; i < all.Count; i++)
        {
            if (all[i].State != NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateActive) continue;
            if (IsFrom(all[i], app)) return true;
        }
        return false;
    }

    public static bool IsFrom(AudioSessionControl session, string app)
    {
        try
        {
            using Process p = Process.GetProcessById((int)session.GetProcessID);
            return p.ProcessName.Equals(app, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; /* it has just ended */ }
    }

    /// <summary>Of the end that is a microphone.</summary>
    public static string? Id
    {
        get
        {
            using var devices = new MMDeviceEnumerator();
            using MMDevice? cable = Find(devices, DataFlow.Capture);
            return cable?.ID;
        }
    }

    public static bool Installed
    {
        get
        {
            using var devices = new MMDeviceEnumerator();
            using MMDevice? output = Find(devices, DataFlow.Render), input = Find(devices, DataFlow.Capture);
            return output != null && input != null;
        }
    }

    /// <summary>Runs VB-Audio's own setup, for which Windows asks the user. True if the cable is there without a restart.</summary>
    public static bool Install()
    {
        string folder = Path.Combine(Store.Folder, "vbcable");
        using (Stream pack = typeof(Cable).Assembly.GetManifestResourceStream(Pack) ?? throw new FileNotFoundException("This build has no driver in it."))
        using (var zip = new ZipArchive(pack))
            zip.ExtractToDirectory(folder, true);

        using var devices = new MMDeviceEnumerator();
        // A new sound device can make itself the default, which would leave the user without sound.
        var usual = new[] { DataFlow.Render, DataFlow.Capture }.SelectMany(flow => new[] { Role.Console, Role.Multimedia, Role.Communications }
            .Where(role => devices.HasDefaultAudioEndpoint(flow, role))
            .Select(role => (Flow: flow, Role: role, Id: devices.GetDefaultAudioEndpoint(flow, role).ID))).ToArray();
        using (Process setup = Process.Start(new ProcessStartInfo(Path.Combine(folder, "VBCABLE_Setup_x64.exe"), "-i -h") { UseShellExecute = true, Verb = "runas", WorkingDirectory = folder })!)
        {
            setup.WaitForExit(120_000);
            Store.Log("VB-CABLE's setup ended: " + (setup.HasExited ? setup.ExitCode : "not yet"));
        }
        bool there = false;
        for (int i = 0; i < 20 && !there; i++)
        {
            Thread.Sleep(1_000);
            there = Installed;
        }
        Thread.Sleep(1_000);
        foreach (var (flow, role, id) in usual)
            if (devices.GetDefaultAudioEndpoint(flow, role).ID != id)
            {
                DefaultDevice.Set(id, role);
                Store.Log($"Default {flow} for {role} is the user's again");
            }
        return there;
    }
}
