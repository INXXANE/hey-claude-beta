using System;
using System.Buffers.Binary;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace HeyClaude;

/// <summary>What the messages mean is written in LinkCodec.kt. The order is part of the format.</summary>
enum LinkMessage : byte { Hello, HelloBack, Bye, Heard, Winner, Calibrate, Adjust }
enum DeviceKind : byte { Phone, Laptop }
sealed record Device(long Id, DeviceKind Kind, string Name);

/// <summary>
/// What paired devices send each other. Every message is signed, and voice training is encrypted,
/// with keys made from the pairing code. LinkCodec.kt in the phone app does exactly the same.
/// </summary>
sealed class LinkCodec
{
    public sealed record Packet(LinkMessage Message, Device From, long Time, float Value = 0, long Subject = 0);

    const int Head = 35, MaxName = 40, Signature = 16, Nonce = 12, GcmTag = 16;
    readonly byte[] _key, _voiceKey;

    public LinkCodec(byte[] key)
    {
        _key = key;
        _voiceKey = HMACSHA256.HashData(key, "hey-claude-voice"u8);
    }

    public static byte[] KeyFrom(string code) => Rfc2898DeriveBytes.Pbkdf2(
        Encoding.ASCII.GetBytes(code), Encoding.ASCII.GetBytes("hey-claude-link-1"), 100_000, HashAlgorithmName.SHA256, 32);

    public static string NewCode() => RandomNumberGenerator.GetInt32(0, 100_000_000).ToString("D8");

    public byte[] Write(Packet p)
    {
        string text = p.From.Name;
        while (Encoding.UTF8.GetByteCount(text) > MaxName) text = text[..^1];
        byte[] name = Encoding.UTF8.GetBytes(text);
        int body = Head + name.Length;
        var bytes = new byte[body + Signature];
        "HCL2"u8.CopyTo(bytes);
        bytes[4] = (byte)p.Message;
        bytes[5] = (byte)p.From.Kind;
        BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(6), p.From.Id);
        BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(14), p.Time);
        BinaryPrimitives.WriteSingleBigEndian(bytes.AsSpan(22), p.Value);
        BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(26), p.Subject);
        bytes[34] = (byte)name.Length;
        name.CopyTo(bytes, Head);
        HMACSHA256.HashData(_key, bytes.AsSpan(0, body)).AsSpan(0, Signature).CopyTo(bytes.AsSpan(body));
        return bytes;
    }

    /// <summary>Null for anything that wasn't sent by a paired device.</summary>
    public Packet? Read(byte[] bytes)
    {
        int body = bytes.Length - Signature;
        if (body is < Head or > Head + MaxName || !bytes.AsSpan(0, 4).SequenceEqual("HCL2"u8)) return null;
        byte[] real = HMACSHA256.HashData(_key, bytes.AsSpan(0, body));
        if (!CryptographicOperations.FixedTimeEquals(real.AsSpan(0, Signature), bytes.AsSpan(body))) return null;
        float value = BinaryPrimitives.ReadSingleBigEndian(bytes.AsSpan(22));
        if (bytes[4] > (byte)LinkMessage.Adjust || bytes[5] > 1 || bytes[34] != body - Head || !float.IsFinite(value)) return null;
        var from = new Device(BinaryPrimitives.ReadInt64BigEndian(bytes.AsSpan(6)), (DeviceKind)bytes[5], Encoding.UTF8.GetString(bytes, Head, body - Head));
        return new Packet((LinkMessage)bytes[4], from, BinaryPrimitives.ReadInt64BigEndian(bytes.AsSpan(14)), value, BinaryPrimitives.ReadInt64BigEndian(bytes.AsSpan(26)));
    }

    public byte[] Encrypt(byte[] plain)
    {
        var all = new byte[Nonce + plain.Length + GcmTag];
        RandomNumberGenerator.Fill(all.AsSpan(0, Nonce));
        using var aes = new AesGcm(_voiceKey, GcmTag);
        aes.Encrypt(all.AsSpan(0, Nonce), plain, all.AsSpan(Nonce, plain.Length), all.AsSpan(Nonce + plain.Length));
        return all;
    }

    /// <summary>Throws CryptographicException for anything that a paired device didn't encrypt.</summary>
    public byte[] Decrypt(byte[] all)
    {
        if (all.Length < Nonce + GcmTag) throw new CryptographicException("Too short");
        var plain = new byte[all.Length - Nonce - GcmTag];
        using var aes = new AesGcm(_voiceKey, GcmTag);
        aes.Decrypt(all.AsSpan(0, Nonce), all.AsSpan(Nonce, plain.Length), all.AsSpan(Nonce + plain.Length), plain);
        return plain;
    }
}
