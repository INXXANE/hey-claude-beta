using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace HeyClaude;

/// <summary>
/// Gives Claude a microphone without the sound of the speakers in it, so that it doesn't hear itself.
/// Claude reads the microphone itself. So the cleaned sound goes into VB-CABLE, a virtual sound device by
/// VB-Audio, and Windows gives Claude, and only Claude, the other end of that as its microphone.
/// </summary>
sealed class EchoGuard : IDisposable
{
    const int IdleMs = 20_000;

    readonly Settings _settings;
    readonly MusicTap _music;
    readonly Thread _thread;
    volatile bool _stop;
    long _until;

    public EchoGuard(Settings settings, MusicTap music)
    {
        _settings = settings;
        _music = music;
        _thread = new Thread(Run) { IsBackground = true, Name = "echo" };
        _thread.Start();
    }

    /// <summary>
    /// Whether the cleaned sound must go on. Claude can keep the cable open for long, also with its button off or
    /// after the user has turned echo cancellation off. Without this app it would then hear nothing at all.
    /// </summary>
    bool Needed()
    {
        long now = Environment.TickCount64;
        if (_settings.CancelEcho && now < Volatile.Read(ref _until)) return true;
        if (now >= _nextLook)
        {
            _nextLook = now + 500;
            _inUse = Cable.HeardBy(ClaudeApp.ProcessName);
        }
        return _inUse;
    }

    long _nextLook;
    bool _inUse;

    /// <summary>Claude listens, or will in a moment.</summary>
    public void Need() => Volatile.Write(ref _until, Environment.TickCount64 + IdleMs);

    void Run()
    {
        bool routed = false;
        long nextCheck = 0;
        string? last = null;
        while (!_stop)
        {
            Thread.Sleep(100);
            try
            {
                if (!_settings.CancelEcho)
                {
                    // Also from an earlier run that was ended before it could tidy up. Nothing else that the user chose is
                    // touched. Again and again, because Windows can keep it for a part of Claude that starts later.
                    if (routed || Environment.TickCount64 >= nextCheck)
                    {
                        nextCheck = Environment.TickCount64 + 5_000;
                        if (routed || OnCable(1, Cable.Id))
                        {
                            _ours = true;
                            Route(null);
                            routed = false;
                        }
                    }
                    if (_ours && Needed())
                    {
                        Store.Log("Claude still has the cable open");
                        Clean();
                    }
                    Thread.Sleep(400);
                    continue;
                }
                if (!routed)
                {
                    using var devices = new MMDeviceEnumerator();
                    using MMDevice? cable = Cable.Find(devices, DataFlow.Capture);
                    if (cable == null) { Thread.Sleep(3_000); continue; }
                    routed = Route(cable.ID);
                    if (!routed) { Thread.Sleep(2_000); continue; }
                }
                if (Needed()) Clean();
            }
            catch (Exception e)
            {
                if (e.Message != last) Store.Log("Echo: " + e.Message);
                last = e.Message;
                Thread.Sleep(2_000);
            }
        }
        // Without this app the cable is silent, so Claude must get the real microphone back.
        try { if (routed) Route(null); }
        catch (Exception e) { Store.Log("Echo: " + e.Message); }
    }

    /// <summary>Only a Claude that this app has put on the cable is fed there. Someone could use the cable for something else.</summary>
    bool _ours;

    static bool OnCable(int flow, string? id)
    {
        if (id == null) return false;
        bool there = false;
        foreach (Process p in Process.GetProcessesByName(ClaudeApp.ProcessName))
            using (p) there |= AppMicrophone.Get((uint)p.Id, flow)?.Contains(id, StringComparison.OrdinalIgnoreCase) == true;
        return there;
    }

    /// <summary>
    /// Claude's voice must never go into the cable, because Claude would hear itself, and the user wouldn't hear it.
    /// And this app's own sound there is the user's voice, so it must be at its full volume.
    /// </summary>
    static void Guard(MMDevice cable)
    {
        if (OnCable(0, cable.ID))
        {
            int back = 0;
            foreach (Process p in Process.GetProcessesByName(ClaudeApp.ProcessName))
                using (p) if (AppMicrophone.Set((uint)p.Id, null, 0)) back++;
            Store.Log($"Claude's voice was set to the cable; it has the usual speakers again: {back}");
        }
        cable.AudioSessionManager.RefreshSessions();
        SessionCollection all = cable.AudioSessionManager.Sessions;
        for (int i = 0; i < all.Count; i++)
        {
            SimpleAudioVolume volume = all[i].SimpleAudioVolume;
            if (all[i].GetProcessID == Environment.ProcessId)
            {
                if (volume.Volume > 0.99f && !volume.Mute) continue;
                Store.Log(FormattableString.Invariant($"The microphone for Claude was at {volume.Volume:F2}"));
                volume.Volume = 1;
                volume.Mute = false;
            }
            else if (!volume.Mute && Cable.IsFrom(all[i], ClaudeApp.ProcessName))
            {
                volume.Mute = true;
                Store.Log("Claude's voice is kept out of its own microphone");
            }
        }
    }

    /// <summary>True if Claude was there to be given that microphone.</summary>
    bool Route(string? id)
    {
        if (id != null) _ours = true;
        Process[] all = Process.GetProcessesByName(ClaudeApp.ProcessName);
        int done = 0;
        foreach (Process p in all) using (p) if (AppMicrophone.Set((uint)p.Id, id)) done++;
        if (all.Length > 0) Store.Log($"{(id == null ? "Claude has the usual microphone again" : "Claude gets the microphone without echo")}: {done} of {all.Length}");
        return done > 0;
    }

    void Clean()
    {
        using var devices = new MMDeviceEnumerator();
        using MMDevice? cable = Cable.Find(devices, DataFlow.Render);
        using MMDevice? microphone = Cable.Real(devices, DataFlow.Capture);
        using MMDevice? speakers = Cable.Real(devices, DataFlow.Render);
        if (cable == null || microphone == null) throw new InvalidOperationException("a sound device is missing");
        var remover = new EchoRemover(Store.Log);
        // Again, because an update of Claude can be a new app to Windows.
        if (_settings.CancelEcho && Cable.Id is string id) Route(id);
        using var output = new CableOutput(cable);
        if (_music.Running && devices.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Console))
        {
            using MMDevice usual = devices.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
            if (usual.ID == microphone.ID)
            {
                Store.Log($"Claude gets the cleaned {microphone.FriendlyName}");
                _music.Claude = output.Write;
                try
                {
                    bool before = _settings.CancelEcho;
                    for (int i = 0; !_stop && before == _settings.CancelEcho && _music.Running && Needed(); i++)
                    {
                        if (i % 10 == 0) Guard(cable);
                        Thread.Sleep(100);
                    }
                }
                finally { _music.Claude = null; }
                return;
            }
        }
        // This app isn't listening itself.
        using var input = new EchoInput(microphone, speakers, remover, output.Write);
        Store.Log($"Cleaning {microphone.FriendlyName}, played by {speakers?.FriendlyName ?? "nothing"}");
        long nextLook = Environment.TickCount64 + 3_000;
        bool same = _settings.CancelEcho;
        Guard(cable);
        while (!_stop && same == _settings.CancelEcho && Needed())
        {
            Thread.Sleep(100);
            if (input.Problem is Exception e) throw e;
            if (Environment.TickCount64 < nextLook) continue;
            nextLook = Environment.TickCount64 + 3_000;
            Guard(cable);
            // Headphones plugged in, for example.
            using MMDevice? m = Cable.Real(devices, DataFlow.Capture), s = Cable.Real(devices, DataFlow.Render);
            if (m?.ID != microphone.ID || s?.ID != speakers?.ID) return;
        }
    }

    public void Dispose()
    {
        _stop = true;
        _thread.Join(3_000);
    }
}

/// <summary>The microphone and a copy of what the speakers play, through the remover.</summary>
sealed class EchoInput : IDisposable
{
    static readonly WaveFormat Format = new(16_000, 16, 1);
    readonly WasapiCapture _microphone;
    readonly MMDevice? _speakers;
    readonly Loopback? _loopback;
    readonly WasapiOut? _silence;
    Exception? _problem;
    public Exception? Problem => _problem ?? _loopback?.Problem;

    public EchoInput(MMDevice microphone, MMDevice? speakers, EchoRemover remover, Action<short[]> clean)
    {
        if (speakers != null)
        {
            // Windows gives nothing at all while nothing plays, and then the time would be lost.
            _silence = new WasapiOut(speakers, AudioClientShareMode.Shared, true, 100);
            _silence.Init(new SilenceProvider(speakers.AudioClient.MixFormat));
            _silence.Play();
            using var devices = new MMDeviceEnumerator();
            _speakers = devices.GetDevice(speakers.ID);
            _loopback = new Loopback(_speakers, sound => remover.Played(sound.Span));
        }
        _microphone = new WasapiCapture(microphone, true, 40) { WaveFormat = Format };
        _microphone.DataAvailable += (_, e) =>
        {
            var ready = new List<short>();
            remover.Heard(MemoryMarshal.Cast<byte, short>(e.Buffer.AsSpan(0, e.BytesRecorded)), ready);
            if (ready.Count > 0) clean(ready.ToArray());
        };
        _microphone.RecordingStopped += (_, e) => _problem ??= e.Exception ?? new IOException("the microphone changed");
        _microphone.StartRecording();
    }

    public void Dispose()
    {
        _microphone.Dispose();
        _loopback?.Dispose();
        _speakers?.Dispose();
        _silence?.Dispose();
    }
}

/// <summary>Plays into the cable, whose other end is Claude's microphone.</summary>
sealed class CableOutput : IDisposable
{
    readonly BufferedWaveProvider _buffer = new(new WaveFormat(16_000, 16, 1)) { BufferDuration = TimeSpan.FromSeconds(2), DiscardOnBufferOverflow = true };
    readonly WasapiOut _out;

    public CableOutput(MMDevice cable)
    {
        _out = new WasapiOut(cable, AudioClientShareMode.Shared, true, 60);
        _out.Init(_buffer);
        _out.Play();
    }

    public void Write(short[] sound)
    {
        // The two devices' clocks differ a little.
        if (_buffer.BufferedDuration.TotalMilliseconds > 400) _buffer.ClearBuffer();
        // The sound comes in pieces. Without some in advance there would be gaps between them.
        if (_buffer.BufferedBytes == 0) _buffer.AddSamples(new byte[3_200], 0, 3_200);
        byte[] bytes = MemoryMarshal.AsBytes(sound.AsSpan()).ToArray();
        _buffer.AddSamples(bytes, 0, bytes.Length);
    }

    public void Dispose() => _out.Dispose();
}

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

/// <summary>What Settings > Sound > Volume mixer does for the devices of one app (flow 0: speakers, 1: microphone). Not public, but the same in all of Windows 11.</summary>
static class AppMicrophone
{
    // After IUnknown (3), IInspectable (3) and 19 others.
    const int SetSlot = 25, GetSlot = 26;
    const string Before = @"\\?\SWD#MMDEVAPI#", After = "#{2eef81be-33fa-4800-9670-1cd474972c3f}";
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int SetEndpoint(IntPtr self, uint process, int flow, int role, IntPtr id);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetEndpoint(IntPtr self, uint process, int flow, int role, out IntPtr id);

    static IntPtr s_factory;
    static IntPtr Factory
    {
        get
        {
            if (s_factory != IntPtr.Zero) return s_factory;
            RoInitialize(1);
            IntPtr name = Text("Windows.Media.Internal.AudioPolicyConfig");
            try
            {
                // Windows 11 and late Windows 10, then older ones.
                foreach (string id in new[] { "ab3d4648-e242-459f-b02f-541c70306324", "2a59116d-6c4f-45e0-a74f-707e3fef9258" })
                {
                    var iid = new Guid(id);
                    if (RoGetActivationFactory(name, ref iid, out s_factory) >= 0) return s_factory;
                }
                s_factory = IntPtr.Zero;
                throw new NotSupportedException("this Windows can't give one app its own microphone");
            }
            finally { WindowsDeleteString(name); }
        }
    }

    static T Method<T>(int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(Factory), slot * IntPtr.Size));

    static IntPtr Text(string s)
    {
        Marshal.ThrowExceptionForHR(WindowsCreateString(s, s.Length, out IntPtr text));
        return text;
    }

    /// <summary>Null for the usual one. Windows remembers it for the app, also after a restart.</summary>
    public static bool Set(uint process, string? id, int flow = 1)
    {
        IntPtr text = id == null ? IntPtr.Zero : Text(Before + id + After);
        try
        {
            bool good = true;
            for (int role = 0; role < 3; role++) good &= Method<SetEndpoint>(SetSlot)(Factory, process, flow, role, text) >= 0 || role == 2;
            return good;
        }
        finally { if (text != IntPtr.Zero) WindowsDeleteString(text); }
    }

    public static string? Get(uint process, int flow = 1)
    {
        if (Method<GetEndpoint>(GetSlot)(Factory, process, flow, 0, out IntPtr text) < 0 || text == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUni(WindowsGetStringRawBuffer(text, out _)); }
        finally { WindowsDeleteString(text); }
    }

    [DllImport("combase.dll")] static extern int RoInitialize(int type);
    [DllImport("combase.dll")] static extern int RoGetActivationFactory(IntPtr name, ref Guid iid, out IntPtr factory);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] static extern int WindowsCreateString(string s, int length, out IntPtr text);
    [DllImport("combase.dll")] static extern int WindowsDeleteString(IntPtr text);
    [DllImport("combase.dll")] static extern IntPtr WindowsGetStringRawBuffer(IntPtr text, out uint length);
}

/// <summary>What Settings > Sound does when the user chooses a device. Not public either.</summary>
static class DefaultDevice
{
    public static void Set(string id, Role role) => Marshal.ThrowExceptionForHR(((IPolicyConfig)new PolicyConfig()).SetDefaultEndpoint(id, role));

    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")] class PolicyConfig { }

    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        void GetMixFormat();
        void GetDeviceFormat();
        void ResetDeviceFormat();
        void SetDeviceFormat();
        void GetProcessingPeriod();
        void SetProcessingPeriod();
        void GetShareMode();
        void SetShareMode();
        void GetPropertyValue();
        void SetPropertyValue();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, Role role);
    }
}
