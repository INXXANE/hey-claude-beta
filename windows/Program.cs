using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace HeyClaude;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length == 3 && args[0] == "--test-detection") return TestDetection(args[1], args[2]);
        if (args.Length == 2 && args[0] == "--test-link")
        {
            string? wrong = LinkTest.Run() ?? CallTest.Run() ?? Address.Test() ?? TurnsTest.Run() ?? TurnsTest.Speech(@"windows\test") ?? NoiseTest.Run(@"windows\test") ?? InterruptTest.Run(@"windows\test") ?? EchoTest.Run();
            File.WriteAllText(args[1], wrong ?? "the link works");
            return wrong == null ? 0 : 1;
        }
        if (args.Length == 2 && args[0] == "--test-echo")
        {
            string report = "";
            var t = new Thread(() =>
            {
                try { report = EchoTest.Live(); }
                catch (Exception e) { report = "FAILED   " + e; }
            });
            t.SetApartmentState(ApartmentState.MTA);
            t.Start();
            t.Join();
            File.WriteAllText(args[1], report);
            return report.TrimEnd().EndsWith("\nPASSED") ? 0 : 1;
        }
        if (args.Length == 2 && args[0] == "--test-driver")
        {
            string report;
            try { report = Cable.Install() ? "installed" : "not there yet"; }
            catch (Exception e) { report = e.ToString(); }
            File.WriteAllText(args[1], report + "\n" + File.ReadAllText(Store.LogPath));
            return report == "installed" ? 0 : 1;
        }
        if (args.Length == 2 && args[0] == "--test-volumes")
        {
            File.WriteAllText(args[1], OtherSound.Describe());
            return 0;
        }
        if (args.Length == 2 && args[0] == "--test-train")
        {
            using var detector = new Detector();
            var enroller = new Enroller(detector.Features);
            foreach (short[] c in Chunks(args[1])) enroller.Accept(c);
            new VoiceStore(Settings.Load().DeviceId).Trained(enroller.Templates);
            return 0;
        }
        if (args.Length == 2 && args[0] == "--test-press")
        {
            string result = "";
            var t = new Thread(() => result = ClaudeApp.StartVoice().ToString());
            t.SetApartmentState(ApartmentState.MTA);
            t.Start();
            t.Join();
            File.WriteAllText(args[1], result);
            return result == "Started" ? 0 : 1;
        }

        if (args.Length == 3 && args[0] == "--replace" && int.TryParse(args[1], out int old))
        {
            Updater.Replace(old, args[2]);
            return 0;
        }

        using var single = new Mutex(true, "HeyClaude.SingleInstance", out bool first);
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, "HeyClaude.Show");
        if (!first)
        {
            show.Set();
            return 0;
        }

        Updater.CleanUp();
        ApplicationConfiguration.Initialize();
        Application.ThreadException += (_, e) => Store.Log("Error: " + e.Exception);
        try
        {
            using var app = new TrayApp(quiet: args.Contains("--quiet"), show);
            Application.Run(app);
        }
        catch (Exception e)
        {
            Store.Log("Could not run: " + e);
            MessageBox.Show("Hey Claude couldn't start.\n\n" + e.Message, "Hey Claude Beta", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
        return 0;
    }

    /// <summary>
    /// Used by the build: scores every 16 kHz mono WAV in a folder, first with the plain model and
    /// then with voice training made from train.wav.
    /// </summary>
    static int TestDetection(string folder, string output)
    {
        using var report = new StreamWriter(output);
        try
        {
            using var detector = new Detector { Threshold = 2, VoiceThreshold = 2 };
            var enroller = new Enroller(detector.Features);
            foreach (short[] c in Chunks(Path.Combine(folder, "train.wav"))) enroller.Accept(c);
            report.WriteLine($"trained {enroller.Templates.Count}");
            // Through the format in which devices share it.
            VoiceBook back = VoiceBook.Read(new VoiceBook().Trained(1, enroller.Templates, 1).ToBytes());
            if (back.Templates.Count != enroller.Templates.Count) throw new InvalidDataException("shared training changed");
            detector.Voice = new VoiceMatcher(back.Templates);
            foreach (string file in Directory.GetFiles(folder, "*.wav").OrderBy(f => f))
            {
                detector.Reset();
                float score = 0, voice = 0;
                foreach (short[] c in Chunks(file))
                {
                    detector.Process(c);
                    score = Math.Max(score, detector.Score);
                    voice = Math.Max(voice, detector.VoiceScore);
                }
                report.WriteLine(FormattableString.Invariant($"{Path.GetFileNameWithoutExtension(file)} {score:F4} {voice:F4}"));
            }
            return 0;
        }
        catch (Exception e)
        {
            report.WriteLine("ERROR " + e);
            return 1;
        }
    }

    internal static System.Collections.Generic.IEnumerable<short[]> Chunks(string wav)
    {
        byte[] bytes = File.ReadAllBytes(wav);
        for (int at = 44; at + FeatureExtractor.Chunk * 2 <= bytes.Length; at += FeatureExtractor.Chunk * 2)
        {
            var chunk = new short[FeatureExtractor.Chunk];
            Buffer.BlockCopy(bytes, at, chunk, 0, chunk.Length * 2);
            yield return chunk;
        }
    }
}
