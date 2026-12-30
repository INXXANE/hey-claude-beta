using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace HeyClaude;

/// <summary>
/// The voice training of all paired devices. Each device has its own page, and a newer page replaces
/// an older one, so wherever and in whatever order they meet, everyone ends up with the same book.
/// It holds numbers, no sound. VoiceBook.kt in the phone app is the same.
/// </summary>
sealed class VoiceBook
{
    /// <summary>No templates means that the training was deleted.</summary>
    public sealed record Page(long Owner, long Stamp, IReadOnlyList<float[]> Templates);

    const int Magic = 0x48434231, MaxPages = 32; // "HCB1"
    public const int MaxTemplates = 40;

    public IReadOnlyList<Page> Pages { get; }
    /// <summary>Everyone's recordings, each only once.</summary>
    public List<float[]> Templates { get; } = new();
    /// <summary>Equal for equal books.</summary>
    public long Tag { get; }

    public VoiceBook(IEnumerable<Page>? pages = null)
    {
        Pages = (pages ?? Array.Empty<Page>()).OrderBy(p => p.Owner).ToList();
        foreach (float[] t in Pages.SelectMany(p => p.Templates))
            if (!Templates.Any(o => o.AsSpan().SequenceEqual(t))) Templates.Add(t);
        if (Pages.Count == 0) return;
        var stamps = new byte[Pages.Count * 16];
        for (int i = 0; i < Pages.Count; i++)
        {
            BinaryPrimitives.WriteInt64BigEndian(stamps.AsSpan(i * 16), Pages[i].Owner);
            BinaryPrimitives.WriteInt64BigEndian(stamps.AsSpan(i * 16 + 8), Pages[i].Stamp);
        }
        Tag = BinaryPrimitives.ReadInt64BigEndian(SHA256.HashData(stamps));
    }

    public VoiceBook Merge(VoiceBook other) =>
        new(Pages.Concat(other.Pages).GroupBy(p => p.Owner).Select(same => same.MaxBy(p => p.Stamp)!));

    /// <summary>That device was trained again.</summary>
    public VoiceBook Trained(long owner, IReadOnlyList<float[]> templates, long now) =>
        Merge(new VoiceBook(new[] { new Page(owner, After(now), templates) }));

    /// <summary>Forgets everyone's training; the empty pages carry that to the other devices.</summary>
    public VoiceBook Cleared(long now) => new(Pages.Select(p => new Page(p.Owner, After(now), Array.Empty<float[]>())));

    /// <summary>Later than every page, even if another device's clock is ahead.</summary>
    long After(long now) => Math.Max(now, (Pages.Count == 0 ? 0 : Pages.Max(p => p.Stamp)) + 1);

    public byte[] ToBytes()
    {
        var bytes = new byte[8 + Pages.Sum(p => 20 + p.Templates.Count * VoiceMatcher.VectorSize * 4)];
        BinaryPrimitives.WriteInt32BigEndian(bytes, Magic);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(4), Pages.Count);
        int at = 8;
        foreach (Page p in Pages)
        {
            BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(at), p.Owner);
            BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(at + 8), p.Stamp);
            BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(at + 16), p.Templates.Count);
            at += 20;
            foreach (float[] t in p.Templates)
                foreach (float v in t) { BinaryPrimitives.WriteSingleBigEndian(bytes.AsSpan(at), v); at += 4; }
        }
        return bytes;
    }

    /// <summary>Throws InvalidDataException when this isn't a training book.</summary>
    public static VoiceBook Read(byte[] bytes)
    {
        int at = 0;
        ReadOnlySpan<byte> Next(int size)
        {
            if (bytes.Length - at < size) throw new InvalidDataException("Too short");
            at += size;
            return bytes.AsSpan(at - size, size);
        }
        static void Check(bool good) { if (!good) throw new InvalidDataException("Damaged"); }

        Check(BinaryPrimitives.ReadInt32BigEndian(Next(4)) == Magic);
        int count = BinaryPrimitives.ReadInt32BigEndian(Next(4));
        Check(count is >= 0 and <= MaxPages);
        var pages = new List<Page>();
        for (int i = 0; i < count; i++)
        {
            long owner = BinaryPrimitives.ReadInt64BigEndian(Next(8)), stamp = BinaryPrimitives.ReadInt64BigEndian(Next(8));
            int size = BinaryPrimitives.ReadInt32BigEndian(Next(4));
            Check(size is >= 0 and <= MaxTemplates);
            var templates = new List<float[]>();
            for (int n = 0; n < size; n++)
            {
                ReadOnlySpan<byte> raw = Next(VoiceMatcher.VectorSize * 4);
                var t = new float[VoiceMatcher.VectorSize];
                for (int k = 0; k < t.Length; k++) t[k] = BinaryPrimitives.ReadSingleBigEndian(raw[(k * 4)..]);
                Check(t.All(v => Math.Abs(v) <= 1.01f));
                templates.Add(t);
            }
            pages.Add(new Page(owner, stamp, templates));
        }
        Check(at == bytes.Length && pages.DistinctBy(p => p.Owner).Count() == count);
        return new VoiceBook(pages);
    }
}
