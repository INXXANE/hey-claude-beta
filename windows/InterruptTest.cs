using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace HeyClaude;

/// <summary>Run by the build: the user interrupts Claude at a normal voice while the speakers are louder than that.</summary>
static class InterruptTest
{
    const int Rate = 16_000;

    static double Power(IEnumerable<short> sound) => sound.Average(s => (double)s * s) + 0.01;

    static short[] Words(string folder, params string[] names) => names
        .SelectMany(n => MemoryMarshal.Cast<byte, short>(File.ReadAllBytes(Path.Combine(folder, n + ".wav")).AsSpan(44)).ToArray())
        .Chunk(320).Where(c => Power(c) > 3_600).SelectMany(c => c).ToArray();

    /// <summary>Returns what is wrong, or null.</summary>
    public static string? Run(string folder)
    {
        // How much louder than the user the echo is, how much the speaker changes the sound, by how much its delay
        // jumps, and how much of the user must come through. Before EchoBands it was 75, 71, 80 and 99 %.
        (double Louder, double Changes, int Jump, double Least)[] scenes = { (0, 0.3, 0, 85), (6, 0.3, 0, 76), (6, 0, 2_600, 85), (6, 0, 0, 95) };
        var wrong = new string?[scenes.Length];
        Parallel.For(0, scenes.Length, i =>
        {
            var (louder, changes, jump, least) = scenes[i];
            var (through, echo) = Play(folder, louder, changes, jump);
            string line = $"the speakers are {louder} dB louder than the user, changing the sound by {changes}, with a jump of {jump / 16} ms: {through:F0} % of the user comes through and {echo:F1} % of the echo";
            Console.WriteLine(line);
            if (through < least || echo > (jump > 0 ? 9 : 1)) wrong[i] = line;
        });
        return wrong.FirstOrDefault(w => w != null);
    }

    static (double User, double Echo) Play(string folder, double louder, double changes, int jump)
    {
        const int Keep = 1 << 14, Piece = 640, Seconds = 120, Usual = 700;
        var random = new Random(5);
        var speaker = new Random(9);
        double[] path = Enumerable.Range(0, 300).Select(i => (random.NextDouble() + random.NextDouble() - 1) * Math.Exp(-i / 80.0)).ToArray();
        double size = Math.Sqrt(path.Sum(x => x * x));
        short[] claude = Words(folder, "train", "no1", "no2", "no3"), user = Words(folder, "no0");
        double echoGain = Usual * Math.Pow(10, louder / 20) / Math.Sqrt(Power(claude)) / size, userGain = Usual / Math.Sqrt(Power(user));
        var remover = new EchoRemover(_ => { });
        var dry = new double[Keep];
        short[] played = new short[Piece], heard = new short[Piece];
        var strict = new List<short>();
        int said = 0, got = 0, alone = 0, back = 0;
        double sign = 1, now = 1;
        for (int at = 0; at + Piece <= Seconds * Rate; at += Piece)
        {
            double speaks = 0;
            for (int i = at; i < at + Piece; i++)
            {
                // Claude speaks for 17 of 20 seconds, and the user in the middle of that.
                double t = i / (double)Rate, sound = t % 20 < 17 ? claude[i % claude.Length] : 0;
                played[i - at] = (short)sound;
                if (i % 60 == 0) sign = speaker.NextDouble() < 1 - changes ? 1 : -1;
                now += 0.2 * (sign - now);
                dry[i % Keep] = now * sound / (1 + 0.25 * Math.Abs(sound / 6_000));
                double voice = t > 25 && t % 20 is >= 8 and < 12 ? userGain * user[i % user.Length] : 0;
                speaks += voice * voice;
                double sum = 10 * (random.NextDouble() - 0.5) + voice;
                int delay = 2_400 + i / (28 * Rate) % 2 * jump;
                for (int k = 0; k < path.Length && k + delay <= i; k++) sum += echoGain * path[k] * dry[(i - delay - k) % Keep];
                heard[i - at] = (short)Math.Clamp(sum, -32768, 32767);
            }
            strict.Clear();
            remover.Played(played);
            remover.Heard(heard, strict);
            double second = at / (double)Rate;
            if (second < 25) continue;
            bool through = strict.Count > 0 && Power(strict) > 10_000;
            if (speaks / Piece > 100_000) (said, got) = (said + 1, got + (through ? 1 : 0));
            else if (second % 20 is < 7.9 or > 12.8 and < 17) (alone, back) = (alone + 1, back + (through ? 1 : 0));
        }
        return (100.0 * got / said, 100.0 * back / alone);
    }
}
