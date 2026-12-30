using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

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

/// <summary>
/// Works out which device answers when several heard the same "Hey Claude": the one that heard it
/// loudest after correction. One device, the arbiter, decides for all, so they can't come to different
/// conclusions; the others decide by themselves only if they hear nothing from it. Times are in
/// milliseconds. Council.kt in the phone app is the same.
/// </summary>
sealed class Council
{
    public enum Verdict { Wait, Me, Other }
    public readonly record struct Level(float Raw, float Adjust) { public float Corrected => Raw + Adjust; }

    public const int Window = 550, Patience = 900, Memory = 1_500;
    readonly long _me;
    readonly object _lock = new();
    readonly Dictionary<long, Level> _levels = new();
    long _startedAt = long.MinValue / 2;
    long? _winner;

    public Council(long me) => _me = me;

    void Join(long now)
    {
        if (now - _startedAt <= Memory) return;
        _startedAt = now;
        _levels.Clear();
        _winner = null;
    }

    /// <summary>Returns whether this is news; every message is sent twice, and only the first one counts.</summary>
    public bool Heard(long now, long id, Level level)
    {
        lock (_lock)
        {
            Join(now);
            return _levels.TryAdd(id, level);
        }
    }

    /// <summary>Someone has settled it. The first word counts.</summary>
    public void Settled(long now, long id)
    {
        lock (_lock)
        {
            Join(now);
            _winner ??= id;
        }
    }

    /// <summary>Another device heard the phrase and nothing has been said about it here yet.</summary>
    public bool Asked(long now)
    {
        lock (_lock) return now - _startedAt <= Memory && _winner == null && _levels.Count > 0 && !_levels.ContainsKey(_me);
    }

    /// <summary>For the arbiter: the device that answers, once, as soon as that can be said.</summary>
    public long? Decide(long now, ICollection<long> others)
    {
        lock (_lock)
        {
            if (_winner != null || _levels.Count == 0 || now - _startedAt > Memory) return null;
            bool complete = _levels.ContainsKey(_me) && others.All(_levels.ContainsKey);
            if (!complete && now - _startedAt < Window) return null;
            return _winner = Loudest();
        }
    }

    /// <summary>Ask after <see cref="Heard"/> for this device, again and again until it isn't Wait.</summary>
    public Verdict Ask(long now)
    {
        lock (_lock)
        {
            if (_winner == null)
            {
                if (now - _startedAt < Patience) return Verdict.Wait;
                _winner = Loudest();
            }
            return _winner == _me ? Verdict.Me : Verdict.Other;
        }
    }

    /// <summary>What every device reported in this round.</summary>
    public Dictionary<long, Level> Levels() { lock (_lock) return new(_levels); }

    long Loudest() => _levels.Count == 0 ? _me : _levels.OrderByDescending(l => l.Value.Corrected).ThenBy(l => l.Key).First().Key;
}

/// <summary>How loud the phrase was, in decibels.</summary>
static class Loudness
{
    public static float Level(IEnumerable<float> rms)
    {
        float[] loudest = rms.TakeLast(15).OrderByDescending(x => x).Take(5).ToArray();
        return loudest.Length == 0 ? 0 : 20 * MathF.Log10(MathF.Max(loudest.Average(), 1));
    }
}

/// <summary>
/// Microphones differ. With all devices side by side, everyone should hear the user equally loudly, so
/// whatever a device hears less than the loudest one is added to it from then on: a laptop at 55 next
/// to a phone at 47 makes the phone's correction 8.
/// </summary>
sealed class Calibration
{
    public const int Times = 3;
    readonly HashSet<long> _ids;
    readonly List<Dictionary<long, float>> _takes = new();
    public Calibration(IEnumerable<long> ids) => _ids = new(ids);
    public int Count => _takes.Count;
    public bool Done => Count >= Times;

    /// <summary>Returns the devices that were missing; the take counts only when there are none.</summary>
    public List<long> Add(Dictionary<long, float> levels)
    {
        List<long> missing = _ids.Where(id => !levels.ContainsKey(id)).ToList();
        if (missing.Count == 0 && !Done) _takes.Add(levels);
        return missing;
    }

    public Dictionary<long, float> Corrections()
    {
        Dictionary<long, float> usual = _ids.ToDictionary(id => id, id => _takes.Average(t => t[id]));
        float loudest = usual.Values.Max();
        return usual.ToDictionary(u => u.Key, u => loudest - u.Value);
    }
}

/// <summary>
/// Talks to the paired devices on the same Wi-Fi: any number of phones and laptops. It exists only
/// while the option is on, and sends to local addresses only. PeerLink.kt in the phone app is the same.
/// </summary>
sealed class PeerLink : IDisposable
{
    public sealed record CalibrationState(int Count, IReadOnlyList<string> Missing, bool Done);

    /// <summary>Where the voice training is kept, and who wants to know. Called from the link's own threads.</summary>
    public sealed class Hooks
    {
        public required Func<VoiceBook> Book { get; init; }
        public required Action<VoiceBook> Merge { get; init; }
        public Action<IReadOnlyList<string>> OnPeers { get; init; } = _ => { };
        public Action<float> OnAdjust { get; init; } = _ => { };
        public Action<CalibrationState?> OnCalibration { get; init; } = _ => { };
        public Action<string> Log { get; init; } = _ => { };
    }

    sealed class Peer
    {
        public required Device Device;
        public required IPEndPoint Address;
        public long SeenAt = Never, Newest, SyncAt = Never;
    }

    public const int Port = 47823;
    const long Never = long.MinValue / 2;
    const int TickMs = 3_000, Gone = 25_000, CalibrationMs = 60_000, SyncAgain = 3_000, SyncTimeout = 10_000, MaxBook = 8_000_000;

    readonly LinkCodec _codec;
    readonly Device _me;
    readonly Hooks _hooks;
    readonly int _port;
    readonly Func<IEnumerable<IPEndPoint>> _everyone;
    readonly Council _council;
    readonly object _lock = new();
    readonly Dictionary<long, Peer> _peers = new();
    /// <summary>Corrections that the other devices haven't confirmed yet.</summary>
    readonly Dictionary<long, float> _unconfirmed = new();
    readonly Timer _timer;
    UdpClient? _socket;
    TcpListener? _server;
    volatile bool _closed;
    float _adjust;
    long _lastSent;
    long _calibratingUntil = Never, _takeAt = Never;
    Calibration? _calibration;
    string _reported = "";

    public PeerLink(byte[] key, Device me, float adjust, Hooks hooks, int port = Port, Func<IEnumerable<IPEndPoint>>? everyone = null)
    {
        _codec = new LinkCodec(key);
        _me = me;
        _adjust = adjust;
        _hooks = hooks;
        _port = port;
        _everyone = everyone ?? LocalBroadcasts;
        _council = new Council(me.Id);
        _timer = new Timer(_ => Quietly(OnTick), null, 0, TickMs);
    }

    static long Now => Environment.TickCount64;

    Dictionary<long, Peer> Present() { lock (_lock) return _peers.Where(p => Now - p.Value.SeenAt < Gone).ToDictionary(p => p.Key, p => p.Value); }
    public bool Connected => Present().Count > 0;
    /// <summary>While this is on, nobody opens Claude: the microphones are being compared.</summary>
    public bool Calibrating => Now < Interlocked.Read(ref _calibratingUntil);

    void OnTick()
    {
        lock (_lock)
        {
            if (_closed) return;
            if (_socket == null) Open();
        }
        Send(LinkMessage.Hello);
        Report();
    }

    void Open()
    {
        var udp = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
        var tcp = new TcpListener(IPAddress.Any, _port);
        try
        {
            // Otherwise Windows reports an unreachable device as an error when receiving.
            if (OperatingSystem.IsWindows()) udp.Client.IOControl(unchecked((int)0x9800000C), new byte[4], null);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, _port));
            tcp.Start();
        }
        catch { udp.Dispose(); tcp.Stop(); throw; }
        _socket = udp;
        _server = tcp;
        Start(() => Receive(udp));
        Start(() => ServeVoice(tcp));
    }

    void Receive(UdpClient socket)
    {
        while (!_closed)
        {
            byte[] bytes;
            IPEndPoint? from = null;
            try { bytes = socket.Receive(ref from); }
            catch (Exception)
            {
                if (_closed) return;
                Thread.Sleep(200);
                continue;
            }
            if (_codec.Read(bytes) is { } p && p.From.Id != _me.Id) Quietly(() => Handle(p, from!));
        }
    }

    void Handle(LinkCodec.Packet p, IPEndPoint address)
    {
        Peer? peer;
        float? correction = null;
        lock (_lock)
        {
            if (!_peers.TryGetValue(p.From.Id, out peer)) _peers[p.From.Id] = peer = new Peer { Device = p.From, Address = address };
            // Nothing recorded and sent again by someone else.
            if (p.Time <= peer.Newest) return;
            peer.Newest = p.Time;
            peer.Device = p.From;
            peer.Address = address;
            peer.SeenAt = p.Message == LinkMessage.Bye ? Never : Now;
            if (p.Message is LinkMessage.Hello or LinkMessage.HelloBack && _unconfirmed.TryGetValue(p.From.Id, out float wanted))
            {
                if (wanted == p.Value) _unconfirmed.Remove(p.From.Id);
                else correction = wanted;
            }
        }
        switch (p.Message)
        {
            case LinkMessage.Hello or LinkMessage.HelloBack:
                if (p.Message == LinkMessage.Hello) Send(LinkMessage.HelloBack, only: address);
                if (correction is { } c) Send(LinkMessage.Adjust, c, p.From.Id);
                if (p.Subject != _hooks.Book().Tag) FetchVoice(peer);
                break;
            case LinkMessage.Heard:
                if (_council.Heard(Now, p.From.Id, new(p.Value, BitConverter.Int32BitsToSingle((int)p.Subject)))) RoundGoesOn();
                break;
            case LinkMessage.Winner:
                _council.Settled(Now, p.Subject);
                break;
            case LinkMessage.Calibrate:
                lock (_lock) if (_calibration == null) Interlocked.Exchange(ref _calibratingUntil, p.Value > 0 ? Now + CalibrationMs : Never);
                break;
            case LinkMessage.Adjust when p.Subject == _me.Id:
                ApplyAdjust(p.Value);
                Send(LinkMessage.Hello);
                break;
        }
        Report();
    }

    void ApplyAdjust(float value)
    {
        if (value == _adjust) return;
        _adjust = value;
        _hooks.Log(FormattableString.Invariant($"Loudness correction is now {value:F1} dB"));
        _hooks.OnAdjust(value);
    }

    void SendTwice(LinkMessage message, float value = 0, long subject = 0)
    {
        Send(message, value, subject);
        Later(40, () => Send(message, value, subject));
    }

    void Send(LinkMessage message, float value = 0, long subject = 0, IPEndPoint? only = null)
    {
        bool hello = message is LinkMessage.Hello or LinkMessage.HelloBack;
        if (hello) (value, subject) = (_adjust, _hooks.Book().Tag);
        IPEndPoint[] known = Present().Values.Select(p => p.Address).ToArray();
        // To each device directly, because Wi-Fi often drops broadcasts. Those only find new ones.
        IEnumerable<IPEndPoint> to = only != null ? new[] { only } : hello || known.Length == 0 ? _everyone().Concat(known) : known;
        lock (_lock)
        {
            if (_socket == null) return;
            _lastSent = Math.Max(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), _lastSent + 1);
            byte[] bytes = _codec.Write(new(message, _me, _lastSent, value, subject));
            foreach (IPEndPoint a in to.Distinct())
            {
                try { _socket.Send(bytes, bytes.Length, a); }
                catch (SocketException) { /* that network is gone; the others may work */ }
            }
        }
    }

    // Who answers

    /// <summary>This device heard the phrase, this loudly.</summary>
    public void Heard(float level)
    {
        if (!_council.Heard(Now, _me.Id, new(level, _adjust))) return;
        SendTwice(LinkMessage.Heard, level, BitConverter.SingleToInt32Bits(_adjust));
        RoundGoesOn();
    }

    /// <summary>
    /// This device heard the phrase. Waits until it's clear who answers, and returns whether it's this one.
    /// </summary>
    public bool Ask(float level)
    {
        Heard(level);
        Council.Verdict v;
        while ((v = _council.Ask(Now)) == Council.Verdict.Wait)
        {
            // Nobody is there who could answer instead.
            if (!Connected) { Claim(); return true; }
            Thread.Sleep(10);
        }
        return v == Council.Verdict.Me;
    }

    public Council.Verdict Verdict() => _council.Ask(Now);
    /// <summary>Another device heard the phrase; answer with <see cref="Heard"/> to take part.</summary>
    public bool Asked() => _council.Asked(Now);

    /// <summary>This device answers, whatever the others think.</summary>
    public void Claim()
    {
        _council.Settled(Now, _me.Id);
        SendTwice(LinkMessage.Winner, subject: _me.Id);
    }

    /// <summary>How loud every device heard the last phrase, for the log.</summary>
    public string Summary()
    {
        lock (_lock)
            return string.Join(", ", _council.Levels().Select(l => FormattableString.Invariant(
                $"{(l.Key == _me.Id ? "here" : _peers.TryGetValue(l.Key, out Peer? p) ? p.Device.Name : "?")} {l.Value.Raw:F0}+{l.Value.Adjust:F0}")));
    }

    void RoundGoesOn()
    {
        if (Calibrating)
        {
            Interlocked.Exchange(ref _calibratingUntil, Now + CalibrationMs);
            Measure();
            return;
        }
        Settle();
        Later(Council.Window, Settle);
    }

    /// <summary>The arbiter is the phone with the lowest id, or without a phone the laptop with the lowest.</summary>
    void Settle()
    {
        Dictionary<long, Peer> others = Present();
        Device arbiter = others.Values.Select(p => p.Device).Append(_me).OrderBy(d => d.Kind).ThenBy(d => d.Id).First();
        if (arbiter.Id != _me.Id || Calibrating) return;
        if (_council.Decide(Now, others.Keys) is { } winner) SendTwice(LinkMessage.Winner, subject: winner);
    }

    // Comparing the microphones

    /// <summary>The user has put all devices side by side and will say the phrase a few times.</summary>
    public void Calibrate()
    {
        Dictionary<long, Peer> others = Present();
        if (others.Count == 0) return;
        lock (_lock) _calibration = new Calibration(others.Keys.Append(_me.Id));
        Interlocked.Exchange(ref _calibratingUntil, Now + CalibrationMs);
        SendTwice(LinkMessage.Calibrate, 1);
        _hooks.OnCalibration(new(0, Array.Empty<string>(), false));
        WatchCalibration();
    }

    public void StopCalibration()
    {
        lock (_lock)
        {
            if (_calibration == null) return;
            _calibration = null;
        }
        Interlocked.Exchange(ref _calibratingUntil, Never);
        SendTwice(LinkMessage.Calibrate, 0);
        _hooks.OnCalibration(null);
    }

    /// <summary>Ends it when nobody says anything any more.</summary>
    void WatchCalibration() => Later(1_000, () =>
    {
        if (_calibration == null) return;
        if (Calibrating) WatchCalibration(); else StopCalibration();
    });

    /// <summary>Looks at the round when everybody has had the time to report.</summary>
    void Measure()
    {
        lock (_lock)
        {
            if (_calibration == null || Now - _takeAt < Council.Memory) return;
            _takeAt = Now;
        }
        Later(Council.Patience, () =>
        {
            Calibration? c;
            List<string> missing;
            lock (_lock)
            {
                if ((c = _calibration) == null) return;
                missing = c.Add(_council.Levels().ToDictionary(l => l.Key, l => l.Value.Raw))
                    .Select(id => _peers.TryGetValue(id, out Peer? p) ? p.Device.Name : _me.Name).ToList();
                if (c.Done) _calibration = null;
            }
            _hooks.Log($"Calibration take {c.Count}: {Summary()}{(missing.Count == 0 ? "" : ", missing " + string.Join(", ", missing))}");
            if (!c.Done)
            {
                _hooks.OnCalibration(new(c.Count, missing, false));
                return;
            }
            Interlocked.Exchange(ref _calibratingUntil, Never);
            SendTwice(LinkMessage.Calibrate, 0);
            foreach (var (id, value) in c.Corrections())
            {
                if (id == _me.Id) { ApplyAdjust(value); continue; }
                lock (_lock) _unconfirmed[id] = value;
                SendTwice(LinkMessage.Adjust, value, id);
            }
            _hooks.OnCalibration(new(c.Count, missing, true));
        });
    }

    // Voice training

    /// <summary>Tells the others that the training here has changed.</summary>
    public void VoiceChanged() => Quietly(() => Send(LinkMessage.Hello));

    /// <summary>One of the two connects, and both send what they have. A phone has no firewall, so it waits.</summary>
    void FetchVoice(Peer peer)
    {
        // Otherwise the other one connects, once it knows about the change.
        bool mine = _me.Kind != peer.Device.Kind ? _me.Kind == DeviceKind.Laptop : _me.Id < peer.Device.Id;
        if (!mine) return;
        lock (_lock)
        {
            if (Now - peer.SyncAt < SyncAgain) return;
            peer.SyncAt = Now;
        }
        Start(() =>
        {
            using (var c = new TcpClient(AddressFamily.InterNetwork))
            {
                if (!c.ConnectAsync(peer.Address.Address, peer.Address.Port).Wait(SyncTimeout)) throw new IOException("No answer");
                c.SendTimeout = c.ReceiveTimeout = SyncTimeout;
                WriteBook(c.GetStream());
                _hooks.Merge(ReadBook(c.GetStream()));
            }
            _hooks.Log("Voice training shared with " + peer.Device.Name);
            VoiceChanged();
        });
    }

    void ServeVoice(TcpListener server)
    {
        while (!_closed)
        {
            TcpClient client;
            try { client = server.AcceptTcpClient(); }
            catch (Exception)
            {
                if (_closed) return;
                Thread.Sleep(200);
                continue;
            }
            Start(() =>
            {
                using (client)
                {
                    client.SendTimeout = client.ReceiveTimeout = SyncTimeout;
                    _hooks.Merge(ReadBook(client.GetStream()));
                    WriteBook(client.GetStream());
                }
                VoiceChanged();
            });
        }
    }

    void WriteBook(Stream s)
    {
        byte[] bytes = _codec.Encrypt(_hooks.Book().ToBytes());
        var size = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(size, bytes.Length);
        s.Write(size);
        s.Write(bytes);
        s.Flush();
    }

    VoiceBook ReadBook(Stream s)
    {
        var head = new byte[4];
        s.ReadExactly(head);
        int size = BinaryPrimitives.ReadInt32BigEndian(head);
        if (size is < 1 or > MaxBook) throw new IOException("Bad size");
        var bytes = new byte[size];
        s.ReadExactly(bytes);
        return VoiceBook.Read(_codec.Decrypt(bytes));
    }

    void Report()
    {
        string[] names = _closed ? Array.Empty<string>() : Present().Values.Select(p => p.Device.Name).Order().ToArray();
        string all = string.Join(", ", names);
        lock (_lock)
        {
            if (all == _reported) return;
            _reported = all;
        }
        _hooks.Log(names.Length == 0 ? "No other device" : "Connected to " + all);
        _hooks.OnPeers(names);
    }

    void Later(int delay, Action block) => Task.Delay(delay).ContinueWith(_ => { if (!_closed) Quietly(block); }, TaskScheduler.Default);
    void Start(Action block) => new Thread(() => Quietly(block)) { IsBackground = true, Name = "link" }.Start();

    /// <summary>A network that comes and goes is normal, and a stranger's data must not stop the link.</summary>
    void Quietly(Action block)
    {
        try { block(); }
        catch (Exception e) { if (!_closed) _hooks.Log("Link: " + (e.InnerException ?? e).Message); }
    }

    /// <summary>Reaches every device on the networks this one is part of, and nothing beyond them.</summary>
    static IEnumerable<IPEndPoint> LocalBroadcasts()
    {
        foreach (NetworkInterface n in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            foreach (UnicastIPAddressInformation u in n.GetIPProperties().UnicastAddresses)
            {
                if (u.Address.AddressFamily != AddressFamily.InterNetwork || u.PrefixLength is 0 or > 30) continue;
                byte[] address = u.Address.GetAddressBytes(), mask = u.IPv4Mask.GetAddressBytes();
                for (int i = 0; i < 4; i++) address[i] |= (byte)~mask[i];
                yield return new IPEndPoint(new IPAddress(address), Port);
            }
        }
    }

    public void Dispose()
    {
        if (_closed) return;
        _timer.Dispose();
        Quietly(() => Send(LinkMessage.Bye));
        _closed = true;
        lock (_lock)
        {
            _socket?.Dispose();
            _server?.Stop();
            _socket = null;
        }
        Report();
    }
}
