using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace HeyClaude;

/// <summary>Turns down every app except Claude, and gives each its own volume back.</summary>
sealed class OtherSound : IDisposable
{
    const float Quiet = 0.15f;
    static string FilePath => Path.Combine(Store.Folder, "volumes.json");

    readonly MMDeviceEnumerator _devices = new();
    readonly List<AudioSessionControl> _claude = new();
    /// <summary>The volumes before, by the name Windows remembers them under.</summary>
    readonly Dictionary<string, float> _before = new();

    static bool IsClaude(AudioSessionControl s) => NameOf(s).Equals(ClaudeApp.ProcessName, StringComparison.OrdinalIgnoreCase);

    static string NameOf(AudioSessionControl s)
    {
        try
        {
            using Process p = Process.GetProcessById((int)s.GetProcessID);
            return p.ProcessName;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return ""; }
    }

    IEnumerable<AudioSessionControl> Sessions()
    {
        foreach (MMDevice device in _devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            SessionCollection all = device.AudioSessionManager.Sessions;
            for (int i = 0; i < all.Count; i++) yield return all[i];
        }
    }

    public List<AudioSessionControl> ClaudeSessions() => Sessions().Where(IsClaude).ToList();

    HashSet<string> _playing = new();

    public void FindClaude()
    {
        _claude.Clear();
        _claude.AddRange(Sessions().Where(IsClaude));
    }

    public void Lower()
    {
        _claude.Clear();
        bool news = false;
        var playing = new HashSet<string>();
        var now = new List<(AudioSessionControl, float)>();
        foreach (AudioSessionControl s in Sessions())
        {
            if (IsClaude(s)) { _claude.Add(s); continue; }
            // Not this app's own chime. A second download can be called "HeyClaude(2)", so the name says nothing.
            if (s.IsSystemSoundsSession || s.GetProcessID == Environment.ProcessId || ClaudeApp.Testing && NameOf(s) == "python") continue; // python: the user in the test
            if (s.State == AudioSessionState.AudioSessionStateActive) playing.Add(NameOf(s));
            string id = s.GetSessionIdentifier;
            if (!_before.TryGetValue(id, out float before))
            {
                _before[id] = before = s.SimpleAudioVolume.Volume;
                news = true;
            }
            if (s.SimpleAudioVolume.Volume > before * Quiet + 0.005f && now.All(n => n.Item1 != s)) now.Add((s, before * Quiet));
        }
        // This app only changes volumes. If something is paused, the log shows when.
        foreach (string name in _playing.Except(playing)) Store.Log(name + " stopped playing by itself");
        _playing = playing;
        // Windows remembers these volumes, so they must come back even if this app is stopped halfway.
        if (news) File.WriteAllText(FilePath, JsonSerializer.Serialize(_before));
        Fade(now);
        if (now.Count > 0)
            Store.Log("Turned down: " + string.Join(", ", now.Select(n => FormattableString.Invariant(
                $"{NameOf(n.Item1)} to {n.Item1.SimpleAudioVolume.Volume:F2}{(n.Item1.State == AudioSessionState.AudioSessionStateActive ? " (playing)" : "")}"))));
        else if (news) Store.Log("Nothing to turn down");
    }

    /// <summary>
    /// Windows keeps the quiet volume of an app that was closed meanwhile, for when it plays again.
    /// Such apps stay in the file until they are seen again.
    /// </summary>
    public void Restore()
    {
        try
        {
            _playing = new();
            int all = _before.Count;
            if (all == 0) return;
            var back = new List<(AudioSessionControl, float)>();
            var seen = new HashSet<string>();
            foreach (AudioSessionControl s in Sessions())
            {
                string id = s.GetSessionIdentifier;
                if (!_before.TryGetValue(id, out float before)) continue;
                seen.Add(id);
                // Unless the user has moved it meanwhile.
                if (Math.Abs(s.SimpleAudioVolume.Volume - before * Quiet) < 0.02f) back.Add((s, before));
            }
            Fade(back);
            foreach (string id in seen) _before.Remove(id);
            if (seen.Count > 0) Store.Log($"Volume back for {seen.Count} of {all}");
            if (_before.Count == 0) File.Delete(FilePath);
            else if (seen.Count > 0) File.WriteAllText(FilePath, JsonSerializer.Serialize(_before));
        }
        catch (Exception e) { Store.Log("Volume not restored: " + e.Message); }
    }

    public void ReadClosed()
    {
        if (!File.Exists(FilePath)) return;
        foreach (var (id, volume) in JsonSerializer.Deserialize<Dictionary<string, float>>(File.ReadAllText(FilePath))!) _before[id] = volume;
    }

    static void Fade(List<(AudioSessionControl Session, float To)> all)
    {
        if (all.Count == 0) return;
        float[] from = all.Select(a => a.Session.SimpleAudioVolume.Volume).ToArray();
        const int steps = 8;
        for (int step = 1; step <= steps; step++)
        {
            for (int i = 0; i < all.Count; i++)
                all[i].Session.SimpleAudioVolume.Volume = from[i] + (all[i].To - from[i]) * step / steps;
            Thread.Sleep(20);
        }
    }

    /// <summary>How loud Claude is speaking.</summary>
    public float Claude() => _claude.Count == 0 ? 0 : _claude.Max(s => s.AudioMeterInformation.MasterPeakValue);

    /// <summary>What says that Claude is recording: Windows' privacy list or its sound sessions. Null if neither does.</summary>
    public string? ClaudeListens()
    {
        if (ClaudeApp.Testing && Environment.GetEnvironmentVariable("HEYCLAUDE_TEST_HIDE_MICROPHONE") == "1") return null;
        if (MicrophoneUse.Blocker() == "Claude") return "the privacy list";
        foreach (MMDevice device in _devices.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
        {
            SessionCollection all = device.AudioSessionManager.Sessions;
            for (int i = 0; i < all.Count; i++)
                if (all[i].State == AudioSessionState.AudioSessionStateActive && IsClaude(all[i])) return "its sound session on " + device.FriendlyName;
        }
        return null;
    }

    /// <summary>For the build's own test: every app that plays something, and its volume.</summary>
    public static string Describe()
    {
        using var sound = new OtherSound();
        return string.Join("\n", sound.Sessions().Select(s => FormattableString.Invariant($"{NameOf(s)}={s.SimpleAudioVolume.Volume:F2}{(s.SimpleAudioVolume.Mute ? " muted" : "")}")));
    }

    public void Dispose()
    {
        _devices.Dispose();
    }
}
