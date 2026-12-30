using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Win32;
using NAudio.Wave;

namespace HeyClaude;

/// <summary>Reads the default microphone in 80 ms pieces and reopens it if it goes away.</summary>
sealed class Microphone : IDisposable
{
    readonly Action<short[]> _onChunk;
    readonly Action<string?> _onProblem;
    readonly short[] _chunk = new short[FeatureExtractor.Chunk];
    readonly object _lock = new();
    readonly Timer _retry;
    WaveInEvent? _wave;
    int _filled;
    bool _wanted;
    readonly TestVoice _test = new();

    public Microphone(Action<short[]> onChunk, Action<string?> onProblem)
    {
        _onChunk = onChunk;
        _onProblem = onProblem;
        _retry = new Timer(_ => { lock (_lock) if (_wanted && _wave == null) Open(); });
    }

    public void Start()
    {
        lock (_lock)
        {
            if (_wanted) return;
            _wanted = true;
            Open();
        }
    }

    public void Stop()
    {
        WaveInEvent? old;
        lock (_lock)
        {
            _wanted = false;
            old = _wave;
            _wave = null;
        }
        old?.Dispose();
    }

    void Open()
    {
        try
        {
            _filled = 0;
            // Many buffers don't make it later, but nothing is lost while the laptop is busy.
            var wave = new WaveInEvent { DeviceNumber = -1, WaveFormat = new WaveFormat(16000, 16, 1), BufferMilliseconds = 40, NumberOfBuffers = 25 };
            wave.DataAvailable += (_, e) => Deliver(wave, e);
            wave.RecordingStopped += (_, e) => Lost(wave, e.Exception);
            wave.StartRecording();
            _wave = wave;
            _onProblem(null);
        }
        catch (Exception e)
        {
            Store.Log("Microphone: " + e.Message);
            _onProblem("Can't use the microphone");
            _retry.Change(3000, Timeout.Infinite);
        }
    }

    void Deliver(WaveInEvent from, WaveInEventArgs e)
    {
        if (from != _wave) return;
        for (int i = 0; i + 1 < e.BytesRecorded; i += 2)
        {
            _chunk[_filled++] = (short)(e.Buffer[i] | (e.Buffer[i + 1] << 8));
            if (_filled < _chunk.Length) continue;
            _filled = 0;
            if (ClaudeApp.Testing) _test.Mix(_chunk);
            _onChunk(_chunk);
        }
    }

    void Lost(WaveInEvent from, Exception? error)
    {
        lock (_lock)
        {
            if (from != _wave) return;
            _wave = null;
            Store.Log("Microphone lost: " + error?.Message);
            if (_wanted) _retry.Change(1000, Timeout.Infinite);
        }
    }

    public void Dispose()
    {
        Stop();
        _retry.Dispose();
    }
}

/// <summary>
/// For the build's own test, whose microphone hears nothing but its speakers: somebody in the room.
/// Says what is in a file as soon as that has changed.
/// </summary>
sealed class TestVoice
{
    static readonly string FilePath = Path.Combine(Path.GetTempPath(), "heyclaude-voice.wav");
    DateTime _seen = DateTime.UtcNow;
    short[] _voice = Array.Empty<short>();
    int _at;

    public void Mix(short[] chunk)
    {
        DateTime written = File.GetLastWriteTimeUtc(FilePath);
        if (written > _seen && File.Exists(FilePath))
            try
            {
                byte[] all = File.ReadAllBytes(FilePath);
                _voice = new short[(all.Length - 44) / 2];
                Buffer.BlockCopy(all, 44, _voice, 0, _voice.Length * 2);
                _at = 0;
                _seen = written;
            }
            catch (IOException) { /* still being written */ }
        for (int i = 0; i < chunk.Length && _at < _voice.Length; i++) chunk[i] = (short)Math.Clamp(chunk[i] + _voice[_at++], -32768, 32767);
    }
}

/// <summary>Asks Windows which apps are using the microphone right now, as shown in Settings > Privacy.</summary>
static class MicrophoneUse
{
    const string Root = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";
    static readonly string[] CallApps = { "zoom", "teams", "webex", "skype", "discord", "slack", "whatsapp", "telegram", "signal" };

    /// <summary>"Claude" while its voice mode runs, the name of a calling app in a call, or null.</summary>
    /// <param name="calls">Only the calling apps.</param>
    public static string? Blocker(bool calls = false)
    {
        try
        {
            using RegistryKey? root = Registry.CurrentUser.OpenSubKey(Root);
            if (root == null) return null;
            foreach (string name in root.GetSubKeyNames().Where(n => n != "NonPackaged"))
                if (Check(root, name, name) is string app && !(calls && app == "Claude")) return app;
            using RegistryKey? desktop = root.OpenSubKey("NonPackaged");
            if (desktop == null) return null;
            foreach (string name in desktop.GetSubKeyNames())
                if (Check(desktop, name, Path.GetFileNameWithoutExtension(name.Replace('#', '\\'))) is string app && !(calls && app == "Claude")) return app;
        }
        catch (Exception e) { Store.Log("Microphone use: " + e.Message); }
        return null;
    }

    static string? Check(RegistryKey parent, string key, string app)
    {
        app = app.ToLowerInvariant();
        if (app.StartsWith("heyclaude")) return null;
        string? match = app.StartsWith("claude") || app.Contains(".claude") || app.Contains("anthropic") || app == ClaudeApp.ProcessName ? "Claude"
            : CallApps.FirstOrDefault(app.Contains);
        if (match == null) return null;
        using RegistryKey? k = parent.OpenSubKey(key);
        if (k?.GetValue("LastUsedTimeStop") is not long stop || stop != 0) return null;
        if (k.GetValue("LastUsedTimeStart") is not long start || start == 0) return null;
        // An app that crashed can stay marked as recording, so check it hasn't been restarted or closed since.
        foreach (Process p in Process.GetProcesses())
            using (p)
                try
                {
                    if (p.ProcessName.Contains(match == "Claude" ? ClaudeApp.ProcessName : match, StringComparison.OrdinalIgnoreCase)
                        && !p.ProcessName.StartsWith("HeyClaude", StringComparison.OrdinalIgnoreCase)
                        && p.StartTime.ToFileTimeUtc() <= start) return match;
                }
                catch { /* a protected process */ }
        return null;
    }
}
