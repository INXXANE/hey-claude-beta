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

/// <summary>Run by the build.</summary>
static class EchoTest
{
    const int Rate = 16_000;

    static short[] Noise(int seconds)
    {
        var random = new Random(7);
        // Comes and goes a little, as speech does.
        return Enumerable.Range(0, seconds * Rate).Select(i => (short)(3000 * (random.NextDouble() + random.NextDouble() - 1) * (1.2 + Math.Sin(i / 3000.0)))).ToArray();
    }

    static double Power(IEnumerable<short> sound) => sound.Average(s => (double)s * s) + 0.01;

    /// <summary>A made-up room. Returns what is wrong, or null.</summary>
    public static string? Run()
    {
        short[] played = Noise(20);
        foreach (int delay in new[] { 1900, -1300 })
        {
            var random = new Random(3);
            double[] path = Enumerable.Range(0, 1200).Select(i => 0.35 * (random.NextDouble() + random.NextDouble() - 1) * Math.Exp(-i / 250.0)).ToArray();
            var echo = new double[played.Length];
            for (int i = 0; i < echo.Length; i++)
                for (int k = 0; k < path.Length; k++)
                    if (i - delay - k is int at && at >= 0 && at < played.Length) echo[i] += path[k] * played[at];
            double Voice(int i) => i >= 14 * Rate && i < 16 * Rate ? 600 * Math.Sin(2 * Math.PI * 440 * i / Rate) : 0;
            var remover = new EchoRemover(_ => { });
            var result = new List<short>();
            var strict = new List<short>();
            int given = 0;
            for (int at = 0; at + 640 <= echo.Length; at += 640)
            {
                // Arrives in small pieces and up to 60 ms late.
                for (; given + 160 <= at + 640 - random.Next(960); given += 160) remover.Played(played.AsSpan(given, 160));
                result.AddRange(remover.Heard(Enumerable.Range(at, 640).Select(i => (short)(echo[i] + Voice(i))).ToArray(), strict));
            }
            if (!remover.Found) return $"echo at {delay} not found";
            var part = Enumerable.Range(16 * Rate + 8000, 2 * Rate).ToArray();
            double less = 10 * Math.Log10(part.Average(i => echo[i] * echo[i]) / Power(part.Select(i => result[i])));
            if (less < 12) return $"echo at {delay} is only {less:F1} dB less";
            var talk = Enumerable.Range(14 * Rate + 4000, 2 * Rate - 8000).ToArray();
            double kept = talk.Sum(i => result[i] * Voice(i - EchoCanceller.Block)) / talk.Sum(i => Voice(i) * Voice(i));
            if (kept < 0.7) return $"only {kept:F2} of the voice is left";
            // Claude must not hear itself at all, also not while the echo isn't known yet, but the user.
            double heard = Math.Sqrt(Power(strict.Skip(2000).Take(12 * Rate))), said = Math.Sqrt(Power(talk.Select(i => strict[i])));
            if (heard > 20) return $"Claude hears itself ({heard:F0})";
            if (said < 250) return $"Claude doesn't hear the user over itself ({said:F0})";
        }
        if ((Speakers() ?? Processed() ?? Long(660, 60, 2_600) ?? Long(180, 10, 160) ?? Answers(0) ?? Answers(80) ?? Answers(960)) is string wrong) return wrong;
        // Headphones: the voice gets through while something plays.
        var deaf = new EchoRemover(_ => { });
        double last = 0;
        for (int at = 0; at + 640 <= played.Length; at += 640)
        {
            deaf.Played(played.AsSpan(at, 640));
            var clean = new List<short>();
            deaf.Heard(Enumerable.Range(at, 640).Select(i => (short)(900 * Math.Sin(i / 7.0))).ToArray(), clean);
            if (clean.Count > 0) last = Power(clean);
        }
        return last < 300_000 ? "with headphones the voice doesn't get through" : null;
    }

    /// <summary>
    /// A laptop that keeps changing the microphone's sound, so that no filter can take the echo out. Claude must
    /// still not hear itself, but the user, who is louder than the echo.
    /// </summary>
    static string? Processed()
    {
        short[] played = Noise(24);
        var random = new Random(5);
        var heard = new short[played.Length];
        double Voice(int i) => i >= 16 * Rate && i < 18 * Rate ? 5_000 * Math.Sin(2 * Math.PI * 440 * i / Rate) : 0;
        double sign = 1, now = 1;
        for (int i = 0; i < heard.Length; i++)
        {
            if (i % 60 == 0) sign = random.NextDouble() < 0.62 ? 1 : -1;
            now += 0.2 * (sign - now);
            heard[i] = (short)((i >= 400 ? 0.5 * now * played[i - 400] : 0) + Voice(i));
        }
        var remover = new EchoRemover(_ => { });
        var strict = new List<short>();
        for (int at = 0; at + 640 <= heard.Length; at += 640)
        {
            remover.Played(played.AsSpan(at, 640));
            remover.Heard(heard.AsSpan(at, 640), strict);
        }
        double echo = Math.Sqrt(Power(heard.Skip(8 * Rate).Take(7 * Rate))), through = Math.Sqrt(Power(strict.Skip(8 * Rate).Take(7 * Rate)));
        double said = Math.Sqrt(Power(strict.Skip(16 * Rate + 8_000).Take(Rate)));
        string line = $"processed: {remover.Less:F0} dB less, the echo is {echo:F0}, Claude hears {through:F0} of it and {said:F0} of the user";
        Console.WriteLine(line);
        return !remover.Found || through > 0.2 * echo || said < 1_800 ? line : null;
    }

    /// <summary>
    /// A long conversation on a Bluetooth speaker, of which the delay jumps now and then. The echo must not come back
    /// after some minutes, and the user must always be able to interrupt.
    /// </summary>
    static string? Long(int seconds, int every, int jump)
    {
        var random = new Random(11);
        double[] path = Enumerable.Range(0, 300).Select(i => 0.35 * (random.NextDouble() + random.NextDouble() - 1) * Math.Exp(-i / 80.0)).ToArray();
        var remover = new EchoRemover(_ => { });
        // Real speech, because noise is much easier to find again.
        short[] speech = new[] { "train", "no0", "no1", "no2", "no3" }.SelectMany(Recording).Chunk(320).Where(c => Power(c) > 3_600).SelectMany(c => c).ToArray();
        // Claude speaks for 8 seconds, then it is quiet for 4. The user interrupts every third answer.
        static bool Speaks(int i) => i / Rate % 12 < 8;
        static double Voice(int i) => i / Rate % 36 == 28 ? 5_000 * Math.Sin(2 * Math.PI * 440 * i / Rate) : 0;
        const int Keep = 1 << 14;
        double[] dry = new double[Keep];
        short[] played = new short[640], heard = new short[640];
        var strict = new List<short>();
        double echo = 0, through = 0;
        int interrupted = 0, lost = 0;
        for (int at = 0; at + 640 <= seconds * Rate; at += 640)
        {
            for (int i = at; i < at + 640; i++)
            {
                double sound = Speaks(i) ? speech[i % speech.Length] : 0;
                played[i - at] = (short)sound;
                dry[i % Keep] = played[i - at];
                int delay = 4_400 + i / (every * Rate) % 2 * jump;
                double sum = Voice(i) + 10 * (random.NextDouble() - 0.5);
                for (int k = 0; k < path.Length && k + delay <= i; k++) sum += path[k] * dry[(i - delay - k) % Keep];
                heard[i - at] = (short)sum;
            }
            strict.Clear();
            remover.Played(played);
            remover.Heard(heard, strict);
            int second = at / Rate;
            // In the last third, and apart from the second in which the user speaks.
            if (second > seconds * 2 / 3 && second % 36 is < 27 or > 30)
            {
                echo += heard.Sum(x => (double)x * x);
                through += strict.Sum(x => (double)x * x);
            }
            if (second > 30 && second % 36 == 28 && at % Rate is >= 8_000 and < 8_640)
            {
                interrupted++;
                if (strict.Count == 0 || Power(strict) < 1_000_000) lost++;
            }
        }
        string line = $"{seconds} s with a jump of {jump / 16} ms every {every} s: Claude hears {100 * through / echo:F1} % of the echo, {lost} of {interrupted} interruptions lost";
        Console.WriteLine(line);
        return through > 0.15 * echo || lost > 0 || interrupted == 0 ? line : null;
    }

    /// <summary>
    /// The user speaks, and then Claude answers. Its first word must not come back as the user's. With Bluetooth the
    /// echo of each answer can come a little sooner or later than that of the one before.
    /// </summary>
    static string? Answers(int most)
    {
        var random = new Random(1);
        double[] path = Enumerable.Range(0, 120).Select(i => 0.35 * (random.NextDouble() + random.NextDouble() - 1) * Math.Exp(-i / 40.0)).ToArray();
        static short[] Words(params string[] names) => names.SelectMany(Recording).Chunk(320).Where(c => Power(c) > 3_600).SelectMany(c => c).ToArray();
        short[] answer = Words("train", "no0", "no1", "no2", "no3"), voice = Words("yes0", "yes1", "yes2", "yes3");
        const int Turn = 10 * Rate, Keep = 1 << 14;
        var remover = new EchoRemover(_ => { });
        double[] dry = new double[Keep];
        short[] played = new short[640], heard = new short[640];
        var strict = new List<short>();
        int delay = 4_400, answers = 0, back = 0, through = 0;
        for (int at = 0; at + 640 <= 30 * Turn; at += 640)
        {
            int turn = at / Turn, second = at % Turn;
            if (second == 0) delay = 4_400 + random.Next(-most, most + 1);
            if (second == 0) through = 0;
            for (int i = at; i < at + 640; i++)
            {
                bool claude = i % Turn is >= 4 * Rate and < 9 * Rate;
                played[i - at] = claude ? answer[i % answer.Length] : (short)0;
                // A small speaker distorts what is loud.
                dry[i % Keep] = played[i - at] / (1 + 0.25 * Math.Abs((int)played[i - at]) / 6_000);
                double sum = 10 * (random.NextDouble() - 0.5) + (i % Turn < 3 * Rate ? 0.8 * voice[i % voice.Length] : 0);
                for (int k = 0; k < path.Length && k + delay <= i; k++) sum += path[k] * dry[(i - delay - k) % Keep];
                heard[i - at] = (short)sum;
            }
            strict.Clear();
            remover.Played(played);
            remover.Heard(heard, strict);
            if (turn < 2 || second < 4 * Rate) continue;
            if (strict.Count > 0 && Power(strict) > 900) through += 40;
            if (second < Turn - 640) continue;
            answers++;
            if (through >= 120) back++;
        }
        string line = $"answers that start up to {most / 16} ms sooner or later: {back} of {answers} come back";
        Console.WriteLine(line);
        return back > answers / 6 ? line : null;
    }

    /// <summary>One of the recordings for the tests, 16 kHz mono.</summary>
    static short[] Recording(string name) => MemoryMarshal.Cast<byte, short>(File.ReadAllBytes($"windows/test/{name}.wav").AsSpan(44)).ToArray();

    /// <summary>Different speakers, each with its own delay, which some also keep changing.</summary>
    static string? Speakers()
    {
        static double Steps(int i) => i < 8 * Rate ? 0 : (i / (5 * Rate) % 3 - 1) * 45;
        static double Drift(int i) => 6.4 * (1 - Math.Cos(2 * Math.PI * i / Rate / 16)) * 1.2;
        (string Name, Func<int, double> Delay, double Least)[] all =
        {
            ("wired", _ => 160, 25),
            ("built in", _ => 640, 25),
            ("a slow one", _ => 1_900, 25),
            ("Bluetooth", _ => 4_400, 25),
            ("Bluetooth that jumps", i => 4_400 + Steps(i), 10),
            ("Bluetooth that drifts", i => 4_400 + Drift(i), 12),
            ("Bluetooth, then wired", i => i < 11 * Rate ? 4_400 : 160, 25),
        };
        short[] played = Noise(24);
        var problems = new List<string>();
        foreach (var (name, delay, least) in all)
        {
            var random = new Random(3);
            double[] path = Enumerable.Range(0, 400).Select(i => 0.35 * (random.NextDouble() + random.NextDouble() - 1) * Math.Exp(-i / 100.0)).ToArray();
            var room = new double[played.Length];
            for (int i = 0; i < room.Length; i++)
                for (int k = 0; k < path.Length && k <= i; k++) room[i] += path[k] * played[i - k];
            var echo = new short[played.Length];
            for (int i = 0; i < echo.Length; i++)
            {
                double at = i - delay(i);
                if (at < 0) continue;
                int whole = (int)at;
                double part = at - whole;
                // Between two samples, so that a drift is smooth.
                echo[i] = (short)((1 - part) * room[whole] + (part > 0 && whole + 1 < room.Length ? part * room[whole + 1] : 0));
            }
            var notes = new List<string>();
            var remover = new EchoRemover(notes.Add);
            var result = new List<short>();
            var strict = new List<short>();
            for (int at = 0; at + 640 <= echo.Length; at += 640)
            {
                remover.Played(played.AsSpan(at, 640));
                result.AddRange(remover.Heard(echo.AsSpan(at, 640), strict));
            }
            // From 7 seconds on, and after switching from 17 on.
            int from = (name.Contains("then") ? 17 : 7) * Rate;
            double less = 10 * Math.Log10(Power(echo.Skip(from)) / Power(result.Skip(from)));
            double heard = Math.Sqrt(Power(strict.Skip(from)));
            string line = $"{name}: {less:F0} dB less, Claude hears {heard:F0}";
            Console.WriteLine(line + (ClaudeApp.Testing ? "; " + string.Join("; ", notes) : ""));
            if (!remover.Found || less < least) problems.Add(line);
        }
        return problems.Count > 0 ? string.Join(", ", problems) : null;
    }

    /// <summary>With real Windows devices: the test machine's microphone hears exactly what its speakers play.</summary>
    public static string Live()
    {
        var report = new StringWriter();
        bool good = true;
        void Check(bool fine, string what)
        {
            report.WriteLine((fine ? "ok       " : "FAILED   ") + what);
            good &= fine;
        }
        using var devices = new MMDeviceEnumerator();
        foreach (MMDevice d in devices.EnumerateAudioEndPoints(DataFlow.All, DeviceState.Active)) report.WriteLine($"{d.DataFlow} {d.FriendlyName}");
        using MMDevice? speakers = Cable.Find(devices, DataFlow.Render), microphone = Cable.Find(devices, DataFlow.Capture);
        Check(speakers != null && microphone != null && Cable.Installed, "the cable is there");
        if (speakers == null || microphone == null) return report.ToString();

        var clean = new List<short>();
        var raw = new List<short>();
        var notes = new List<string>();
        using (var listen = new WasapiCapture(microphone, true, 40) { WaveFormat = new WaveFormat(Rate, 16, 1) })
        using (var output = new CableOutput(speakers))
        {
            listen.DataAvailable += (_, e) => { lock (raw) for (int i = 0; i + 1 < e.BytesRecorded; i += 2) raw.Add(BitConverter.ToInt16(e.Buffer, i)); };
            listen.StartRecording();
            var remover = new EchoRemover(notes.Add);
            using (new EchoInput(microphone, speakers, remover, c => { lock (clean) clean.AddRange(c); }))
            {
                short[] played = Noise(15);
                var clock = Stopwatch.StartNew();
                for (int at = 0; at < played.Length; at += 320)
                {
                    output.Write(played.AsSpan(at, 320).ToArray());
                    while (clock.ElapsedMilliseconds < at / 16 - 60) Thread.Sleep(5);
                }
            }
            listen.StopRecording();
        }
        int unprocessed = 0;
        try
        {
            using (new RawMicrophone(microphone, sound => Interlocked.Add(ref unprocessed, sound.Length))) Thread.Sleep(2_000);
            Check(unprocessed > Rate, $"the microphone can be heard without processing ({unprocessed})");
        }
        catch (Exception e) { Check(false, "the microphone without processing: " + e.Message); }
        report.WriteLine($"{string.Join("; ", notes)}; raw {raw.Count}, clean {clean.Count}");
        if (raw.Count < 14 * Rate || clean.Count < 14 * Rate) Check(false, "sound arrives");
        else
        {
            double before = Power(raw.Skip(9 * Rate).Take(4 * Rate)), after = Power(clean.Skip(9 * Rate).Take(4 * Rate));
            Check(before > 10_000, $"what is written into the cable comes out of its other end ({Math.Sqrt(before):F0})");
            Check(before / after > 16, $"the echo is {10 * Math.Log10(before / after):F0} dB less");
        }

        // The laptop is so busy that some of the speakers' sound gets lost.
        {
            var all = new List<short>();
            var speaker = new List<short>();
            using MMDevice same = devices.GetDevice(speakers.ID);
            using (var listen = new WasapiCapture(microphone, true, 40) { WaveFormat = new WaveFormat(Rate, 16, 1) })
            using (var output = new CableOutput(speakers))
            using (var loopback = new Loopback(same, c => { lock (speaker) speaker.AddRange(c.ToArray()); }))
            {
                listen.DataAvailable += (_, e) => { lock (all) all.AddRange(MemoryMarshal.Cast<byte, short>(e.Buffer.AsSpan(0, e.BytesRecorded)).ToArray()); };
                listen.StartRecording();
                short[] played = Noise(14);
                var clock = Stopwatch.StartNew();
                for (int at = 0; at < played.Length; at += 320)
                {
                    if (at == 7 * Rate) loopback.Stall = 1_600;
                    output.Write(played.AsSpan(at, 320).ToArray());
                    while (clock.ElapsedMilliseconds < at / 16 - 60) Thread.Sleep(5);
                }
                listen.StopRecording();
                double? Apart(int second) => new EchoDelay().Find(all.Skip(second * Rate).Take(EchoDelay.Size / 2).ToArray(), speaker.Skip(second * Rate).Take(EchoDelay.Size / 2).ToArray());
                double? first = Apart(4), last = Apart(11);
                Check(loopback.Lost > 300 && first != null && last != null && Math.Abs(last.Value - first.Value) < EchoRemover.Head / 2,
                    $"after {loopback.Lost:F0} ms of the speakers' sound were lost, the echo is where it was: {first / 16:F1} and {last / 16:F1} ms");
            }
        }

        static CableOutput Open(MMDevice device)
        {
            for (int i = 0; ; i++)
            {
                try { return new CableOutput(device); }
                catch (System.Runtime.InteropServices.COMException) when (i < 40) { Thread.Sleep(50); }
            }
        }

        (int soon, int later) Moved(bool old)
        {
            using MMDevice? other = devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).FirstOrDefault(d => d.ID != speakers.ID);
            if (other == null) return (-1, -1);
            MusicTap.LetThrough = old;
            DefaultDevice.Set(speakers.ID, Role.Console);
            Thread.Sleep(500);
            var all = new List<short>();
            var claude = new List<short>();
            int moved = 0;
            using (var tap = new MusicTap { Wanted = true, Claude = c => { lock (claude) claude.AddRange(c); } })
            using (var listen = new WasapiCapture(microphone, true, 40) { WaveFormat = new WaveFormat(Rate, 16, 1) })
            {
                CableOutput output = new(speakers);
                listen.DataAvailable += (_, e) =>
                {
                    short[] part = MemoryMarshal.Cast<byte, short>(e.Buffer.AsSpan(0, e.BytesRecorded)).ToArray();
                    lock (all) all.AddRange(part);
                    tap.Hear(part, _ => { });
                };
                listen.StartRecording();
                short[] played = Noise(16);
                var clock = Stopwatch.StartNew();
                for (int at = 0; at < played.Length; at += 320)
                {
                    if (at == 9 * Rate)
                    {
                        DefaultDevice.Set(other.ID, Role.Console);
                        lock (claude) moved = claude.Count;
                        // Both can be the two entrances of the same cable, and only one of them can be used at a time.
                        output.Dispose();
                        output = Open(other);
                    }
                    output.Write(played.AsSpan(at, 320).ToArray());
                    while (clock.ElapsedMilliseconds < at / 16 - 60) Thread.Sleep(5);
                }
                listen.StopRecording();
                output.Dispose();
            }
            double loud = Math.Sqrt(Power(all.Skip(5 * Rate).Take(3 * Rate)));
            // How many ms of the echo Claude got.
            int Echo(IEnumerable<short> part) => 20 * part.Chunk(320).Count(c => Math.Sqrt(Power(c)) > loud / 5);
            // While the sound moves, and after that, when a test computer that stalls can still cause a short burst.
            int soon = Echo(claude.Skip(moved).Take(3 * Rate)), later = Echo(claude.Skip(moved + 3 * Rate));
            string when = string.Join(", ", claude.Skip(moved).Chunk(320).Select((c, i) => (at: 20 * i, loud: Math.Sqrt(Power(c)))).Where(c => c.loud > loud / 5).Take(12).Select(c => $"{c.at} ms: {c.loud:F0}"));
            if (when != "") report.WriteLine($"echo after the move at {when}");
            report.WriteLine($"the sound moves to {other.FriendlyName}, {(old ? "as before" : "now")}: loudness {loud:F0}, at the end {Math.Sqrt(Power(all.TakeLast(2 * Rate))):F0}, Claude gets {soon} ms of its echo in the first 3 s, {later} ms after that");
            return loud < 100 ? (-1, -1) : (soon, later);
        }
        // Whether the old way lets an echo through depends on the moment, so it gets a few tries. The new way must never.
        int unguarded = 0, now = 0, later = 0;
        for (int i = 0; i < 4 && unguarded is >= 0 and < 40; i++)
        {
            unguarded = Moved(true).soon;
            var (soon, after) = Moved(false);
            now = soon < 0 || now < 0 ? -1 : Math.Max(now, soon);
            later = Math.Max(later, after);
        }
        Check(unguarded >= 40, "without silence at that moment, the test shows an echo when the sound moves to other speakers");
        Check(now is >= 0 and < 40 && later < 200, "Claude doesn't hear itself when the sound moves to other speakers");

        uint me = (uint)Environment.ProcessId;
        bool set = AppMicrophone.Set(me, microphone.ID);
        string? got = AppMicrophone.Get(me);
        Check(set && got?.Contains(microphone.ID, StringComparison.OrdinalIgnoreCase) == true, $"one app gets its own microphone ({got})");
        AppMicrophone.Set(me, null);
        Check(string.IsNullOrEmpty(AppMicrophone.Get(me)), "and the usual one again");
        DefaultDevice.Set(speakers.ID, Role.Console);
        Check(devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console).ID == speakers.ID, "a default device can be set");
        report.WriteLine(good ? "PASSED" : "NOT PASSED");
        return report.ToString();
    }
}
