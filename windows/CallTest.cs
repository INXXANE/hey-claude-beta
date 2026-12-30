using System;
using System.Collections.Generic;
using System.Linq;

namespace HeyClaude;

/// <summary>Run by the build: what Claude gets to hear in different scenes, and when a call is started again.</summary>
static class CallTest
{
    /// <summary>Returns what is wrong, or null.</summary>
    public static string? Run() => Scenes() ?? Catching() ?? Keeping();

    const int Me = 1, Friend = 2;

    /// <summary>
    /// "5 me 3" is: after 5 seconds, a voice for 3 seconds. Others are "claude", "phrase", "again", "call", "stranger", "friend"
    /// and "unclear". The numbers at the end are for each voice how much of it Claude must hear, in percent.
    /// </summary>
    static readonly (string What, string Scene, string Heard)[] All =
    {
        ("the first question", "1 phrase 0, 1 me 3", "100"),
        ("an answer within 8 seconds", "1 phrase 0, 1 me 3, 5 claude 4, 11 me 3", "100 100"),
        ("the voice is checked late in the window", "1 phrase 0, 1 me 3, 5 claude 4, 15 me 3", "100 100"),
        ("something said much later", "1 phrase 0, 1 me 3, 5 claude 4, 30 me 5", "100 0"),
        ("the phrase opens it again", "1 phrase 0, 1 me 3, 5 claude 4, 30 phrase 0, 30 me 5", "100 100"),
        ("interrupting Claude", "1 phrase 0, 1 me 3, 5 claude 20, 15 me 3", "100 100"),
        ("a stranger late in the window", "1 phrase 0, 1 me 3, 5 claude 4, 15 stranger 4", "100 0"),
        ("a voice that isn't clear, late in the window", "1 phrase 0, 1 me 3, 5 claude 4, 15 unclear 4", "100 0"),
        ("a friend answers the user before Claude does", "1 phrase 0, 1 me 3, 5 friend 4, 11 me 4", "100 0 0"),
        ("a friend asks Claude something after its answer", "1 phrase 0, 1 me 3, 5 claude 4, 11 friend 4", "100 100"),
        ("somebody without a profile says the phrase", "1 phrase 0, 1 stranger 4, 6 claude 4, 15 stranger 3", "100 100"),
        ("another app is in a call", "1 phrase 0, 1 me 3, 5 claude 4, 10 call 0, 11 me 4", "100 0"),
        ("a call that was started again, and nobody speaks to it", "1 again 0, 20 me 5", "0"),
        ("words said while it was started again", "1 again 0, 2 me 3", "100"),
        ("nothing was said to Claude", "2 me 4", "0"),
    };

    static string? Scenes()
    {
        foreach (var (what, scene, heard) in All)
        {
            var door = new Doorman(_ => { }) { KnowsVoices = true };
            var parts = scene.Split(", ").Select(p => p.Split(' ')).Select(p => (At: int.Parse(p[0]) * 1000, Who: p[1], For: int.Parse(p[2]) * 1000)).ToList();
            var voices = parts.Where(p => p.Who is "me" or "friend" or "stranger" or "unclear").ToList();
            var got = new int[voices.Count];
            for (int now = 0; now < 60_000; now += 40)
            {
                foreach (var p in parts.Where(p => p.At == now))
                {
                    if (p.Who == "phrase") door.Phrase(now, now < 2_000);
                    if (p.Who == "again") door.Phrase(now, true, true);
                    if (p.Who == "call") door.OtherCall(true);
                }
                if (now == 4_000) door.Connected(now);
                door.ClaudeSpeaks(now, parts.Any(p => p.Who == "claude" && now >= p.At && now < p.At + p.For));
                int index = voices.FindIndex(v => now >= v.At && now < v.At + v.For);
                foreach (var v in voices)
                {
                    if (now == v.At) door.Speaks(now, true);
                    if (now == v.At + 1_600) door.Voice(now, v.Who switch { "me" => Me, "friend" => Friend, _ => null }, v.Who != "unclear");
                    if (now == v.At + v.For) door.Speaks(now, false);
                }
                // Every voice has its own loudness, so that it can be found again.
                short[] sound = Enumerable.Repeat((short)(index < 0 ? 0 : 1_000 * (index + 1)), 640).ToArray();
                foreach (short s in door.Pass(sound, now)) if (s != 0) got[s / 1_000 - 1]++;
            }
            int[] least = heard.Split(' ').Select(int.Parse).ToArray();
            for (int i = 0; i < voices.Count; i++)
            {
                double part = 100.0 * got[i] / (voices[i].For * 16);
                if (Math.Abs(part - least[i]) > 8) return $"{what}: Claude hears {part:F0} % of voice {i + 1} instead of {least[i]} %";
            }
        }
        return null;
    }

    /// <summary>Words that had to wait arrive in the right order and speed, and later ones aren't late any more.</summary>
    static string? Catching()
    {
        var door = new Doorman(_ => { });
        var result = new List<short>();
        short count = 1_000;
        door.Phrase(0, true);
        for (int now = 0; now < 20_000; now += 16)
        {
            bool speaks = now is < 3_000 or > 5_000 and < 7_000 or > 9_000 and < 11_000;
            if (now % 1_000 == 0) door.Speaks(now, speaks);
            if (now == 4_000) door.Connected(now);
            short level = speaks ? ++count : (short)0;
            result.AddRange(door.Pass(Enumerable.Repeat(level, 256).ToArray(), now));
        }
        short[] heard = result.Where((_, i) => i % 256 == 0).ToArray();
        short[] words = heard.Where(x => x != 0).ToArray();
        for (int i = 1; i < words.Length; i++) if (words[i] != words[i - 1] + 1) return $"words are missing or in a wrong order: {words[i - 1]}, {words[i]}";
        if (words.Length != count - 1_000) return $"{words.Length} of {count - 1_000} pieces arrive";
        int late = (Array.LastIndexOf(heard, count) - 11_000 / 16) * 16;
        return late > 400 ? $"the last words are still {late} ms late" : null;
    }

    static string? Keeping()
    {
        string? Check(string what, Func<CallKeeper, int?> play, int? expected)
        {
            var keeper = new CallKeeper();
            int? got = play(keeper);
            return got == expected ? null : $"{what}: started again after {got?.ToString() ?? "never"} ms instead of {expected?.ToString() ?? "never"}";
        }
        static int? End(CallKeeper k, long now, bool running = true) { k.Watch(now, false); return k.Ended(now, running, out _); }
        return Check("Claude ends it", k => { k.Phrase(0); return End(k, 60_000); }, 0)
            ?? Check("no phrase since the laptop was turned on", k => End(k, 60_000), null)
            ?? Check("the user hangs up", k => { k.Phrase(0); k.Watch(58_000, true); return End(k, 60_000); }, null)
            ?? Check("after the user has hung up", k => { k.Phrase(0); k.Watch(58_000, true); End(k, 60_000); return End(k, 90_000); }, null)
            ?? Check("the user clicked something in Claude long before", k => { k.Phrase(0); k.Watch(50_000, true); return End(k, 60_000); }, 0)
            ?? Check("nobody could see who it was", k => { k.Phrase(0); k.Watch(50_000, false); return k.Ended(60_000, true, out _); }, null)
            ?? Check("Claude's app was closed", k => { k.Phrase(0); return End(k, 60_000, false); }, null)
            ?? Check("the laptop slept", k => { k.Phrase(0); k.Stop(); return End(k, 60_000); }, null)
            ?? Check("a short call", k => { k.Phrase(0); return End(k, 5_000); }, 3_000)
            ?? Check("three short calls", k => { k.Phrase(0); End(k, 5_000); k.Started(9_000); End(k, 14_000); k.Started(30_000); return End(k, 35_000); }, null)
            ?? Check("a long call after short ones", k => { k.Phrase(0); End(k, 5_000); k.Started(9_000); return End(k, 90_000); }, 0)
            ?? Check("it can't connect", k => { k.Phrase(0); End(k, 60_000); k.Failed(out _); k.Failed(out _); return k.Failed(out _); }, null);
    }
}
