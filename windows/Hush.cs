using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using NAudio.CoreAudioApi;

namespace HeyClaude;

/// <summary>
/// Mutes Claude for the moment in which this app presses its microphone button, because Claude makes a
/// sound for that. When the user presses it, the sound stays.
/// </summary>
sealed class Hush : IDisposable
{
    /// <summary>Windows remembers that an app is muted. So this file is there until it isn't any more.</summary>
    static string FilePath => Path.Combine(Store.Folder, "muted.txt");

    readonly Thread _thread;
    readonly int _after;
    long _until = long.MaxValue;
    /// <summary>
    /// So long after the press the sound is over, whether or not Claude's button has changed by then. Claude may
    /// answer right after that, and its first words must not be lost.
    /// </summary>
    const int Sound = 1_200;
    static volatile Hush? _now;

    /// <param name="after">So many ms longer than the pressing.</param>
    public Hush(int after)
    {
        _after = after;
        _now = this;
        _thread = new Thread(Run) { IsBackground = false, Name = "hush" };
        _thread.Start();
    }

    /// <summary>Returns at once.</summary>
    public void Dispose() => EndIn(_after);

    /// <summary>The button of a voice mode that is already open was pressed.</summary>
    public static void Pressed() => _now?.EndIn(Sound);

    void EndIn(int ms) => Volatile.Write(ref _until, Math.Min(Volatile.Read(ref _until), Environment.TickCount64 + ms));

    void Run()
    {
        // The longest that finding and pressing the button takes, if Claude must be opened first.
        long last = Environment.TickCount64 + 45_000;
        var muted = new List<AudioSessionControl>();
        long since = 0;
        try
        {
            using var sound = new OtherSound();
            while (Environment.TickCount64 < Math.Min(last, Volatile.Read(ref _until)))
            {
                // Again and again, because Claude can open its sound only now.
                foreach (AudioSessionControl s in sound.ClaudeSessions())
                {
                    if (s.SimpleAudioVolume.Mute) continue; // by the user, or already
                    if (muted.Count == 0)
                    {
                        File.WriteAllText(FilePath, "");
                        since = Environment.TickCount64;
                    }
                    s.SimpleAudioVolume.Mute = true;
                    muted.Add(s);
                }
                Thread.Sleep(50);
            }
        }
        catch (Exception e) { Store.Log("Claude's own sound: " + e.Message); }
        if (muted.Count == 0) return;
        int back = 0;
        foreach (AudioSessionControl s in muted)
            try
            {
                s.SimpleAudioVolume.Mute = false;
                back++;
            }
            catch (Exception e) { Store.Log("Claude is still muted: " + e.Message); }
        if (back == muted.Count) File.Delete(FilePath);
        Store.Log($"Claude's own sound was muted for the button: {back} of {muted.Count} back after {Environment.TickCount64 - since} ms");
    }

    /// <summary>If this app was ended in such a moment. True if nothing is left to do.</summary>
    public static bool Repair(OtherSound sound)
    {
        if (!File.Exists(FilePath)) return true;
        bool found = false;
        foreach (AudioSessionControl s in sound.ClaudeSessions())
        {
            s.SimpleAudioVolume.Mute = false;
            found = true;
        }
        if (!found) return false;
        File.Delete(FilePath);
        Store.Log("Claude isn't muted any more");
        return true;
    }
}
