using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace HeyClaude;

/// <summary>Run by the build: noise gets quieter, but neither quiet words nor what another device in the room plays get lost.</summary>
static class NoiseTest
{
    const int Rate = 16_000;

    static double Db(ReadOnlySpan<short> sound)
    {
        double sum = 0.01;
        foreach (short s in sound) sum += (double)s * s;
        return 10 * Math.Log10(sum / sound.Length);
    }

    static short[] Through(short[] sound)
    {
        using var filter = new NoiseFilter();
        // In the pieces in which the echo canceller gives it.
        short[] all = sound.Concat(new short[NoiseFilter.Delay + EchoCanceller.Block]).Chunk(EchoCanceller.Block).SelectMany(filter.Clean).ToArray();
        return all[NoiseFilter.Delay..(NoiseFilter.Delay + sound.Length)];
    }

    static short[] At(double db, double[] wave)
    {
        double now = Math.Sqrt(wave.Average(x => x * x)), factor = Math.Pow(10, db / 20) / now;
        return wave.Select(x => (short)Math.Clamp(x * factor, -32768, 32767)).ToArray();
    }

    static double[] Fan(int count, Random random)
    {
        double low = 0;
        return Enumerable.Range(0, count).Select(_ => (low += 0.08 * (random.NextDouble() - 0.5 - low)) + 0.02 * (random.NextDouble() - 0.5)).ToArray();
    }

    /// <summary>Chords with a beat, as from a phone.</summary>
    static double[] Music(int count)
    {
        double[][] chords = { new[] { 220.0, 277, 330 }, new[] { 196.0, 247, 294 }, new[] { 174.0, 220, 262 } };
        return Enumerable.Range(0, count).Select(i =>
        {
            double t = i % 12_000 / (double)Rate;
            return chords[i / 12_000 % 3].Sum(f => Enumerable.Range(1, 4).Sum(h => Math.Sin(2 * Math.PI * f * h * t) / h)) * Math.Exp(-2 * t) + 6 * Math.Sin(2 * Math.PI * 70 * t) * Math.Exp(-30 * t);
        }).ToArray();
    }

    /// <summary>Returns what is wrong, or null.</summary>
    public static string? Run(string folder)
    {
        var random = new Random(4);
        string? wrong = null;
        void Check(bool good, string what)
        {
            Console.WriteLine(what);
            if (!good) wrong ??= "noise filter: " + what;
        }
        foreach (double level in new[] { 60.0, 45, 30 })
        {
            short[] fan = At(level, Fan(10 * Rate, random)), music = At(level, Music(10 * Rate));
            double less = Db(fan) - Db(Through(fan).AsSpan(2 * Rate)), lost = Db(music) - Db(Through(music).AsSpan(2 * Rate));
            Check(less > 8, $"a fan at {level} dB gets {less:F1} dB quieter");
            Check(lost < 13, $"music from another device at {level} dB gets {lost:F1} dB quieter");
        }
        foreach (float gain in new[] { 1f, 0.1f, 0.02f })
            foreach (string name in new[] { "no0", "no1", "no2", "no3" })
            {
                short[] said = Program.Chunks(Path.Combine(folder, name + ".wav")).SelectMany(c => c).Select(s => (short)MathF.Round(s * gain)).ToArray();
                short[] heard = Through(said);
                double most = said.Chunk(320).Max(c => Db(c));
                var words = Enumerable.Range(0, said.Length / 320).Where(i => Db(said.AsSpan(i * 320, 320)) > most - 25)
                    .Select(i => Db(said.AsSpan(i * 320, 320)) - Db(heard.AsSpan(i * 320, 320))).ToArray();
                double start = words.Take(8).Average(), usual = words.OrderBy(x => x).ElementAt(words.Length / 2), worst = words.OrderBy(x => x).ElementAt(words.Length * 95 / 100);
                Check(start < 3 && usual < 2 && worst < 10, $"{name} at volume {gain}: {usual:F1} dB quieter, the beginning {start:F1}, the faintest parts {worst:F1}");
            }
        using var filter = new NoiseFilter();
        var piece = new short[EchoCanceller.Block];
        for (int i = 0; i < 50; i++) filter.Clean(piece);
        var clock = Stopwatch.StartNew();
        for (int i = 0; i < 500; i++) filter.Clean(piece);
        double each = clock.Elapsed.TotalMilliseconds / 500;
        Check(each < 8, $"16 ms of sound take {each:F2} ms");
        return wrong;
    }
}
