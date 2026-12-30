using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace HeyClaude;

sealed class Settings
{
    public float Threshold { get; set; } = 0.25f;
    public float VoiceThreshold { get; set; } = 0.65f;
    /// <summary>Quiet other sound during a conversation, and turn Claude's microphone off after it.</summary>
    public bool TakeTurns { get; set; } = true;
    /// <summary>Seconds of silence after Claude's answer until its microphone goes off and other sound comes back.</summary>
    public int Silence { get; set; } = Turns.AfterClaude / 1000;
    /// <summary>Take the speakers' sound out of Claude's microphone. Needs VB-CABLE.</summary>
    public bool CancelEcho { get; set; }
    /// <summary>
    /// Claude's microphone stays on during a call, this app decides what Claude hears, and a call that Claude ends is
    /// started again. Needs <see cref="CancelEcho"/>.
    /// </summary>
    public bool AlwaysOn { get; set; } = true;
    /// <summary>Give new voices in the room a profile of their own.</summary>
    public bool LearnVoices { get; set; }
    /// <summary>Only those with a profile that allows it may start Claude.</summary>
    public bool OnlyKnown { get; set; }
    /// <summary>Hey Claude is used on more devices, so they agree on who answers.</summary>
    public bool LinkOn { get; set; }
    public string LinkCode { get; set; } = "";
    /// <summary>Added to the measured loudness, because microphones differ.</summary>
    public float LinkAdjust { get; set; }
    /// <summary>Tells this device apart from the user's others.</summary>
    public long DeviceId { get; set; }

    static string FilePath => Path.Combine(Store.Folder, "settings.json");

    public static Settings Load()
    {
        Settings s;
        try { s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings(); }
        catch { s = new Settings(); }
        if (s.DeviceId == 0)
        {
            s.DeviceId = Random.Shared.NextInt64(1, long.MaxValue);
            s.Save();
        }
        return s;
    }

    public void Save()
    {
        try { lock (this) File.WriteAllText(FilePath, JsonSerializer.Serialize(this)); }
        catch (Exception e) { Store.Log("Settings not saved: " + e.Message); }
    }
}

static class Store
{
    public static readonly string Folder = Directory.CreateDirectory(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HeyClaude")).FullName;
    public static string LogPath => Path.Combine(Folder, "log.txt");
    static readonly object Lock = new();

    /// <summary>What the app did and when. Never what was said.</summary>
    public static void Log(string text)
    {
        lock (Lock)
        {
            try
            {
                var info = new FileInfo(LogPath);
                if (info.Exists && info.Length > 400_000)
                {
                    // The newer half stays.
                    string all = File.ReadAllText(LogPath);
                    File.WriteAllText(LogPath, all[(all.IndexOf('\n', all.Length / 2) + 1)..]);
                }
                File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.f}  {text}{Environment.NewLine}");
            }
            catch { /* logging must never break the app */ }
        }
    }

    public static string ReadLog()
    {
        lock (Lock) return File.Exists(LogPath) ? File.ReadAllText(LogPath) : "";
    }

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool StartsWithWindows
    {
        get
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue("HeyClaude") is string;
        }
        set
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue("HeyClaude", $"\"{Environment.ProcessPath}\" --quiet");
            else key.DeleteValue("HeyClaude", false);
        }
    }
}

/// <summary>Keeps the voice training of this and all paired devices.</summary>
sealed class VoiceStore
{
    static string BookPath => Path.Combine(Store.Folder, "voices.bin");
    /// <summary>Where versions before 1.0.8 kept this laptop's training.</summary>
    static string OldPath => Path.Combine(Store.Folder, "voice.bin");
    readonly long _me;
    readonly object _lock = new();

    public VoiceBook Book { get; private set; } = new();
    /// <summary>Raised from any thread.</summary>
    public event Action? Changed;

    public VoiceStore(long me)
    {
        _me = me;
        try
        {
            if (File.Exists(BookPath)) Book = VoiceBook.Read(File.ReadAllBytes(BookPath));
            else if (File.Exists(OldPath)) Trained(ReadOld());
        }
        catch (Exception e) { Store.Log("Voice training unreadable: " + e.Message); }
    }

    public void Merge(VoiceBook other) => Update(b => b.Merge(other));
    public void Trained(IReadOnlyList<float[]> templates) => Update(b => b.Trained(_me, templates, Now));
    public void Clear() => Update(b => b.Cleared(Now));

    static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    void Update(Func<VoiceBook, VoiceBook> change)
    {
        lock (_lock)
        {
            VoiceBook next = change(Book);
            if (next.Tag == Book.Tag) return;
            File.WriteAllBytes(BookPath + ".tmp", next.ToBytes());
            File.Move(BookPath + ".tmp", BookPath, true);
            Book = next;
        }
        Changed?.Invoke();
    }

    static List<float[]> ReadOld()
    {
        byte[] bytes = File.ReadAllBytes(OldPath);
        const int size = VoiceMatcher.VectorSize * sizeof(float);
        if (bytes.Length % size != 0) throw new InvalidDataException("Damaged");
        var list = new List<float[]>();
        // Training added from a file could make this longer than one device's share.
        for (int at = 0; at < bytes.Length && list.Count < VoiceBook.MaxTemplates; at += size)
        {
            var v = new float[VoiceMatcher.VectorSize];
            Buffer.BlockCopy(bytes, at, v, 0, size);
            list.Add(v);
        }
        return list;
    }
}
