using System;
using System.IO;
using System.Linq;

namespace HeyClaude;

/// <summary>Run by the build: plays through conversations, and looks for speech in quiet recordings.</summary>
static class TurnsTest
{
    /// <summary>Returns what is wrong, or null.</summary>
    public static string? Run()
    {
        var random = new Random(1);
        const double end = Turns.AfterClaude / 1000.0, talk = Turns.InTalk / 1000.0;
        // Seconds of: the user speaking, silence or Claude speaking; and when it should be over.
        (string, double)[] scenes =
        {
            ("nothing", 10),
            // The chime when voice mode opens.
            ("claude 1", 11),
            ("claude 1, think 8, user 3, think 5, claude 6", 23 + talk),
            // Too quiet to be heard here, but Claude heard it.
            ("claude 1, think 5, claude 6", 12 + end),
            ("user 3, think 5, claude 6", 14 + talk),
            ("user 3, think 30, claude 6", 39 + talk),
            ("user 3, think 2, claude 5, think 2, user 4, think 3, claude 5", 24 + talk),
            ("user 3, think 2, claude 5, think 2, user 4, think 3, claude 5, think 11, user 5, think 2, claude 3", 45 + talk),
            // A goodbye.
            ("user 3, think 2, claude 5, think 2, user 4, think 3, claude 5, think 4, user 1, think 2, claude 2", 33 + end),
            // Claude breathes between sentences.
            ("user 3, claude 5, think 2, claude 5", 15 + talk),
            ("user 3, think 2, claude 90, think 2, user 60, think 20, claude 40", 217 + talk),
        };
        foreach (var (scene, over) in scenes)
        {
            var turns = new Turns(0);
            long now = 0, echo = 0;
            bool ended = false;
            void Play(string who, double seconds)
            {
                for (long until = now + (long)(seconds * 1000); now < until && !ended; now += 50)
                {
                    bool first = who == "claude" && now >= echo;
                    if (who == "claude") echo = now + 400;
                    bool heard = who == "user" ? random.NextDouble() < 0.5 : now < echo;
                    ended = turns.Over(now, heard, who == "claude" && (first || random.NextDouble() < 0.7) ? 0.1f : 0);
                }
            }
            if (scene != "nothing")
                foreach (string part in scene.Split(", "))
                    Play(part.Split(' ')[0], double.Parse(part.Split(' ')[1]));
            if (ended) return $"conversation \"{scene}\" was cut off after {now / 1000.0} s";
            Play("nobody", 60);
            if (Math.Abs(now / 1000.0 - over) > 1.5) return $"conversation \"{scene}\" ended after {now / 1000.0} s instead of {over} s";
        }
        // The other sound comes back sooner than the microphone goes off, and goes down again for the user.
        var calm = new Turns(0);
        string sound = "";
        for (long t = 0; t < 40_000 && !calm.Over(t, t < 3_000 || t is > 18_000 and < 20_000, t is > 5_000 and < 10_000 ? 0.1f : 0); t += 50)
            if (sound == "" || sound.EndsWith("back") != calm.Calm(t)) sound += $" {t / 1000}{(calm.Calm(t) ? "back" : "quiet")}";
        if (sound != " 0quiet 13back 18quiet") return "the other sound was" + sound;
        var longer = new Turns(0) { Silence = 12_000 };
        long when = 0;
        while (when < 60_000 && !longer.Over(when, false, when is > 2_000 and < 8_000 ? 0.1f : 0)) when += 50;
        if (Math.Abs(when - 20_000) > 200) return $"with 12 seconds of silence it ended after {when / 1000.0} s";
        // Claude hears itself through the speakers and answers that every two seconds.
        var loop = new Turns(0, true);
        long at = 0;
        while (at < 300_000 && !loop.Over(at, false, at % 7_000 < 5_000 ? 0.1f : 0)) at += 50;
        if (at > 40_000 || !loop.Alone) return $"Claude talked to itself for {at / 1000.0} s";
        var update = new Turns(0, true);
        for (at = 0; at < 20_000; at += 50) if (update.Over(at, false, at % 5_000 < 4_000 ? 0.1f : 0)) return "an update with pauses was cut off";
        return null;
    }

    /// <summary>Speech has to be found with any microphone, and other sound must not pass for it.</summary>
    public static string? Speech(string folder)
    {
        foreach (float gain in new[] { 1f, 0.3f, 0.1f, 0.03f, 0.01f })
            foreach (string file in Directory.GetFiles(folder, "no*.wav"))
            {
                // The phrase as loud as these recordings, around 60 dB.
                using var detector = new SpeechDetector(40 + 20 * MathF.Log10(gain));
                int found = Program.Chunks(file).Count(c => detector.Accept(c.Select(s => (short)MathF.Round(s * gain)).ToArray()));
                if (found < 10) return $"{Path.GetFileName(file)} at volume {gain}: speech only in {found} of the pieces";
            }
        var random = new Random(1);
        (string, Func<int, double>)[] others =
        {
            ("silence", _ => 0),
            ("noise", _ => 1500 * (random.NextDouble() - 0.5)),
            ("a tone", i => 500 * Math.Sin(i / 9.0)),
        };
        foreach (var (name, wave) in others)
        {
            using var detector = new SpeechDetector(0);
            int found = Enumerable.Range(0, 125).Count(c => detector.Accept(Enumerable.Range(c * 1280, 1280).Select(i => (short)wave(i)).ToArray()));
            if (found > 0) return $"{name} passes for speech {found} times";
        }
        // A song that is much quieter than the user was.
        using var song = new SpeechDetector(45);
        int sung = Program.Chunks(Path.Combine(folder, "no1.wav")).Count(c => song.Accept(c.Select(s => (short)(s * 0.03)).ToArray()));
        if (sung > 0) return "a quiet voice from elsewhere counts as the user";

        // Somebody sings from this laptop's own speakers, louder than that. The user speaks 15 dB louder.
        short[] singer = Enumerable.Repeat(0, 6).SelectMany(_ => new[] { "no0.wav", "no2.wav", "no3.wav" }).SelectMany(f => Program.Chunks(Path.Combine(folder, f)).SelectMany(c => c)).ToArray();
        short[] user = Program.Chunks(Path.Combine(folder, "no1.wav")).SelectMany(c => c).ToArray();
        int says = singer.Length - user.Length - 16_000;
        double[] path = Enumerable.Range(0, 1200).Select(i => (i == 0 ? 0.15 : 0) + 0.04 * (random.NextDouble() - 0.5) * Math.Exp(-i / 250.0)).ToArray();
        var remover = new EchoRemover(_ => { });
        using SpeechDetector clean = new(45), plain = new(45);
        int alone = 0, before = 0, spoken = 0;
        for (int c = 0; c + 1280 <= singer.Length; c += 1280)
        {
            remover.Played(singer.AsSpan(c, 1280));
            var mic = new short[1280];
            for (int i = 0; i < mic.Length; i++)
            {
                int at = c + i;
                double sum = random.NextDouble() * 10 - 5;
                for (int k = 0; k < path.Length && at - 1500 - k >= 0; k++) sum += path[k] * singer[at - 1500 - k];
                if (at >= says && at - says < user.Length) sum += user[at - says];
                mic[i] = (short)Math.Clamp(sum, -32768, 32767);
            }
            bool heard = clean.Accept(remover.Heard(mic)), without = plain.Accept(mic);
            // The filter needs a few seconds at first.
            if (c >= says) spoken += heard ? 1 : 0;
            else if (c > 8 * 16_000) (alone, before) = (alone + (heard ? 1 : 0), before + (without ? 1 : 0));
        }
        if (before < 10) return $"the song in the test is too quiet ({before})";
        return alone > 2 ? $"a song from the laptop's own speakers counts as the user {alone} times, without removing it {before} times"
            : spoken < 10 ? $"the user isn't heard over a song ({spoken})" : null;
    }
}
