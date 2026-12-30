using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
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

    /// <summary>Decides what Claude hears while its microphone is always on.</summary>
    public Doorman Door { get; } = new(Store.Log);

    /// <summary>Claude's microphone can stay on, because it only hears what this app gives it.</summary>
    public bool AlwaysOn => _settings.AlwaysOn && _settings.CancelEcho && _settings.TakeTurns && (_routed || NoCable) && Listening;
    /// <summary>The test machines have no cable. There the rules work the same, only Claude hears everything.</summary>
    static readonly bool NoCable = ClaudeApp.Testing && Environment.GetEnvironmentVariable("HEYCLAUDE_TEST_ALWAYS") == "1";
    volatile bool _routed, _listening;
    /// <summary>This app is on. Otherwise nobody would tell the door who speaks.</summary>
    public bool Listening { get => _listening; set => _listening = value; }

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
                            _routed = routed = false;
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
                    _routed = routed = Route(cable.ID);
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
        using var noise = new NoiseFilter();
        // What this laptop plays is out already. The rest of the noise is taken out only for Claude, not for finding the phrase.
        void Give(short[] sound)
        {
            short[] clean = noise.Clean(sound);
            output.Write(AlwaysOn ? Door.Pass(clean, Environment.TickCount64) : clean);
        }
        if (_music.Running && devices.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Console))
        {
            using MMDevice usual = devices.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
            if (usual.ID == microphone.ID)
            {
                Store.Log($"Claude gets the cleaned {microphone.FriendlyName}");
                _music.Claude = Give;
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
        using var input = new EchoInput(microphone, speakers, remover, Give);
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
