using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace HeyClaude;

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
