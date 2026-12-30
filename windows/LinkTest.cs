using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;

namespace HeyClaude;

/// <summary>Run by the build. The phone app checks the same values and plays through the same scenes in LinkTest.kt.</summary>
static class LinkTest
{
    static float[] Template(int seed) => Enumerable.Range(0, VoiceMatcher.VectorSize).Select(i => (i * 7 + seed) % 100 / 1000f).ToArray();
    static List<float[]> Templates(int count, int seed) => Enumerable.Range(seed, count).Select(Template).ToList();
    static string Hex(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();

    static void Check(bool good, string what) { if (!good) throw new Exception(what); }

    static void Until(string what, Func<bool> condition)
    {
        long end = Environment.TickCount64 + 12_000;
        while (!condition())
        {
            Check(Environment.TickCount64 < end, "never happened: " + what);
            Thread.Sleep(10);
        }
    }

    /// <summary>Returns what is wrong, or null.</summary>
    public static string? Run()
    {
        try
        {
            Formats();
            Network();
            return null;
        }
        catch (Exception e) { return e.Message; }
    }

    static void Formats()
    {
        byte[] key = LinkCodec.KeyFrom("12345678");
        Check(Hex(key) == "fadcc862953fe96d32fa0c5def3106d186f3eaa5aa3b3c04ff78a9b26966549c", "key differs from the phone's");
        var codec = new LinkCodec(key);
        byte[] bytes = codec.Write(new(LinkMessage.Heard, new(-7, DeviceKind.Laptop, "Büro"), 1700000000123, -3.25f, 42));
        Check(Hex(bytes) == "48434c320301fffffffffffffff90000018bcfe5687bc0500000000000000000002a0542c3bc726fa60739760bd78ba16c5f9d1446faf640", "message differs from the phone's");
        Check(codec.Read(bytes) is { Value: -3.25f, Subject: 42, From: { Id: -7, Name: "Büro" } }, "message misread");
        bytes[15]++;
        Check(codec.Read(bytes) == null, "changed message accepted");
        Check(Hex(codec.Decrypt(codec.Encrypt(new byte[] { 1, 2, 3 }))) == "010203", "encryption");

        VoiceBook a = new VoiceBook().Trained(1, Templates(10, 0), 100), b = new VoiceBook().Trained(2, Templates(10, 5), 200);
        VoiceBook both = a.Merge(b);
        Check(both.Tag == b.Merge(a).Tag && both.Templates.Count == 15, "training merged wrongly");
        Check(both.Tag.ToString("x16") == "7d2e5f1bf1e12996", "training tag differs from the phone's");
        VoiceBook back = VoiceBook.Read(both.ToBytes());
        Check(back.Tag == both.Tag && back.Templates[3].SequenceEqual(both.Templates[3]), "training misread");
        VoiceBook gone = both.Cleared(0);
        Check(gone.Merge(both).Templates.Count == 0, "deleted training came back");

        var c = new Calibration(new long[] { 1, 2 });
        Check(c.Add(new() { [1] = 47 }).Single() == 2, "missing device not noticed");
        for (int i = 0; i < 3; i++) c.Add(new() { [1] = 46 + i, [2] = 54 + i });
        Check(c.Done && c.Corrections()[1] == 8 && c.Corrections()[2] == 0, "correction isn't the difference");
    }

    static void Network()
    {
        IPEndPoint[] home = Enumerable.Range(47901, 4).Select(p => new IPEndPoint(IPAddress.Loopback, p)).ToArray();
        byte[] key = LinkCodec.KeyFrom("12345678");
        var books = Enumerable.Range(0, 3).Select(i => new VoiceBook().Trained(i + 1, Templates(10, i * 20), 100)).ToArray();
        var adjust = new float[3];
        PeerLink.CalibrationState? state = null;
        PeerLink Make(int i, byte[] k, long id, DeviceKind kind) => new(k, new(id, kind, "d" + i), 0, new()
        {
            Book = () => i < 3 ? books[i] : new VoiceBook(),
            Merge = other => { if (i < 3) lock (books) books[i] = books[i].Merge(other); },
            OnAdjust = v => adjust[i] = v,
            OnCalibration = s => { if (i == 2) state = s; },
        }, 47901 + i, () => home);

        PeerLink phone = Make(0, key, 1, DeviceKind.Phone), first = Make(1, key, 2, DeviceKind.Laptop), second = Make(2, key, 3, DeviceKind.Laptop);
        PeerLink stranger = Make(3, LinkCodec.KeyFrom("87654321"), 9, DeviceKind.Phone);
        PeerLink[] links = { phone, first, second };
        try
        {
            Until("training is shared", () => books.All(b => b.Templates.Count == 30));
            Check(!stranger.Connected, "a stranger was let in");

            long from = Environment.TickCount64;
            bool answer = false;
            var asking = new Thread(() => answer = second.Ask(60));
            asking.Start();
            Until("the phone is asked", phone.Asked);
            phone.Heard(40);
            first.Heard(50);
            asking.Join();
            Check(answer, "the loudest one didn't answer");
            Check(Environment.TickCount64 - from < 500, "slow although everyone had reported");
            Check(phone.Verdict() == Council.Verdict.Other && first.Verdict() == Council.Verdict.Other, "two answered");
            Thread.Sleep(1600);

            second.Calibrate();
            Until("calibration starts", () => links.All(l => l.Calibrating));
            for (int take = 1; take <= Calibration.Times; take++)
            {
                phone.Heard(47);
                first.Heard(53);
                Until("the laptop is asked", second.Asked);
                second.Heard(55);
                Until("take " + take, () => state!.Count == take);
                Thread.Sleep(700);
            }
            Until("corrections arrive", () => adjust.SequenceEqual(new float[] { 8, 2, 0 }));
            Until("calibration ends", () => !links.Any(l => l.Calibrating) && state!.Done);

            books[1] = books[1].Cleared(200);
            first.VoiceChanged();
            Until("deletion is shared", () => books.All(b => b.Templates.Count == 0));

            phone.Dispose();
            first.Dispose();
            Until("they leave", () => !second.Connected);
            from = Environment.TickCount64;
            Check(second.Ask(60) && Environment.TickCount64 - from < 100, "it waited for devices that had gone");
        }
        finally { foreach (PeerLink l in links.Append(stranger)) l.Dispose(); }
    }
}
