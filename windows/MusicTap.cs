using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;

namespace HeyClaude;

/// <summary>
/// While this laptop plays something, takes that out of what the microphone hears, so that "Hey Claude"
/// is heard over music. It needs no driver, because only this app gets to hear the result.
/// </summary>
sealed class MusicTap : IDisposable
{
    const float Silent = 0.0005f;
    const int Pause = 30_000;
    /// <summary>In dB: good enough, and clearly better.</summary>
    const double Fine = 8, Clearly = 4;
    /// <summary>The microphone's power and the speakers' level from which on music counts as loud enough to compare.</summary>
    const double Heard = 1e5, Playing = 0.03;

    readonly Thread _thread;
    readonly short[] _chunk = new short[FeatureExtractor.Chunk];
    volatile EchoRemover? _remover;
    volatile bool _stop, _wanted;
    EchoRemover? _last;
    int _filled;
    long _heardAt;
    readonly List<short> _forClaude = new();
    /// <summary>Instead of the usual microphone, where that is processed so much that the echo can't be taken out.</summary>
    volatile bool _useRaw;
    float _rawGain = 1;
    /// <summary>The microphone for which this is better, and the pair of devices for which it has been tried.</summary>
    string? _rawBetter, _tried;
    double _usualPower, _rawPower;
    readonly TestVoice _test = new();
    Action<short[]>? _pass;
    readonly object _hearing = new();
    /// <summary>The speakers in which no echo was found: headphones.</summary>
    string? _silent;

    /// <summary>
    /// Until when Claude hears nothing, because the sound has just moved to other speakers. Nothing takes its echo out
    /// until those are found, and Claude would answer itself.
    /// </summary>
    long _quietUntil;
    volatile bool _changed;
    const int Longest = 3_000, Settle = 800;
    /// <summary>For the test: as it was before, to compare.</summary>
    internal static bool LetThrough;

    void Quiet(int ms) => Volatile.Write(ref _quietUntil, LetThrough || ms == 0 ? 0 : Environment.TickCount64 + ms);

    /// <summary>Windows says at once when other speakers become the usual ones.</summary>
    sealed class Watch(MusicTap tap) : IMMNotificationClient
    {
        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string id)
        {
            if (flow != DataFlow.Render || role != Role.Console) return;
            tap.Quiet(Longest);
            tap._changed = true;
        }
        public void OnDeviceStateChanged(string id, DeviceState state) { }
        public void OnDeviceAdded(string id) { }
        public void OnDeviceRemoved(string id) { }
        public void OnPropertyValueChanged(string id, PropertyKey key) { }
    }

    public MusicTap()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "music" };
        _thread.Start();
    }

    /// <summary>Whether the microphone is on.</summary>
    public bool Wanted { set => _wanted = value; }

    /// <summary>Claude gets this app's microphone too, cleaned more strictly. Knowing the echo from the music before, it needn't be learned first.</summary>
    public Action<short[]>? Claude { get => _claude; set => _claude = value; }
    volatile Action<short[]>? _claude;

    /// <summary>What the microphone hears without this laptop's own sound. Raised on the microphone's thread; the piece is used again after that.</summary>
    public event Action<short[]>? Clean;

    /// <summary>Whether music is so loud right now that some of the user's voice is lost with it.</summary>
    public bool Loud => _loud && Running;
    volatile bool _loud;

    /// <summary>Whether sound comes from the microphone.</summary>
    public bool Running => _wanted && Environment.TickCount64 - Volatile.Read(ref _heardAt) < 1_000;

    /// <summary>On the microphone's thread. Passes on pieces of the same size, now or together with a later one.</summary>
    public void Hear(short[] sound, Action<short[]> pass)
    {
        Volatile.Write(ref _heardAt, Environment.TickCount64);
        _usualPower += 0.02 * (Power(sound) - _usualPower);
        lock (_hearing)
        {
            _pass = pass;
            if (!_useRaw) Take(sound, 1, pass);
        }
    }

    static double Power(short[] sound)
    {
        double sum = 0;
        foreach (short s in sound) sum += (double)s * s;
        return sum / Math.Max(1, sound.Length);
    }

    void Take(short[] sound, float gain, Action<short[]> pass)
    {
        Action<short[]>? claude = _claude;
        if (claude != null && Environment.TickCount64 < Volatile.Read(ref _quietUntil))
        {
            Action<short[]> usual = claude;
            claude = part => usual(new short[part.Length]);
        }
        EchoRemover? remover = _remover;
        if (remover != _last) _filled = 0;
        _last = remover;
        if (remover == null)
        {
            claude?.Invoke(sound);
            Clean?.Invoke(sound);
            pass(sound);
            return;
        }
        _forClaude.Clear();
        short[] clean = remover.Heard(sound, claude == null ? null : _forClaude);
        if (_forClaude.Count > 0) claude?.Invoke(Louder(_forClaude.ToArray(), gain));
        foreach (short s in Louder(clean, gain))
        {
            _chunk[_filled++] = s;
            if (_filled < _chunk.Length) continue;
            _filled = 0;
            Clean?.Invoke(_chunk);
            pass(_chunk);
        }
    }

    static short[] Louder(short[] sound, float gain)
    {
        if (gain != 1) for (int i = 0; i < sound.Length; i++) sound[i] = (short)Math.Clamp(sound[i] * gain, -32768, 32767);
        return sound;
    }

    void Run()
    {
        string? last = null;
        int failed = 0;
        using var watched = new MMDeviceEnumerator();
        var watch = new Watch(this);
        try { watched.RegisterEndpointNotificationCallback(watch); }
        catch (Exception e) { Store.Log("Can't see when the speakers change: " + e.Message); }
        while (!_stop)
        {
            Thread.Sleep(_claude == null ? 500 : 100);
            if (!_wanted || ClaudeApp.Testing && Environment.GetEnvironmentVariable("HEYCLAUDE_TEST_NO_TAP") == "1") continue;
            try
            {
                using var devices = new MMDeviceEnumerator();
                using MMDevice? speakers = Cable.Real(devices, DataFlow.Render);
                if (speakers != null && (_claude != null || speakers.AudioMeterInformation.MasterPeakValue > Silent)) Listen(devices, speakers);
                failed = 0;
            }
            catch (Exception e)
            {
                if (e.Message != last) Store.Log("Speakers: " + e.Message);
                last = e.Message;
                // Speakers that have just gone are a reason to look for the others at once.
                Thread.Sleep(++failed > 3 ? 5_000 : 100);
            }
            finally { _remover = null; }
        }
        try { watched.UnregisterEndpointNotificationCallback(watch); } catch (COMException) { }
    }

    void Listen(MMDeviceEnumerator devices, MMDevice speakers)
    {
        var remover = new EchoRemover(Store.Log) { Silent = speakers.ID == _silent };
        // Windows gives nothing at all while nothing plays, and then the time would be lost.
        using var silence = new WasapiOut(speakers, AudioClientShareMode.Shared, true, 100);
        silence.Init(new SilenceProvider(speakers.AudioClient.MixFormat));
        silence.Play();
        EchoRemover? second = null;
        RawMicrophone? raw = null;
        using MMDevice same = devices.GetDevice(speakers.ID);
        using var loopback = new Loopback(same, sound =>
        {
            remover.Played(sound.Span);
            Volatile.Read(ref second)?.Played(sound.Span);
        });
        _changed = false;
        _remover = remover;
        // What these speakers played just before that is still on its way through the room.
        if (Environment.TickCount64 < Volatile.Read(ref _quietUntil)) Quiet(Settle);
        Store.Log("Taking the sound of " + speakers.FriendlyName + " out of the microphone's");
        long heard = Environment.TickCount64;
        long found = 0, rawSince = 0;
        int loud = 0;
        void HearRaw(short[] sound)
        {
            if (ClaudeApp.Testing) _test.Mix(sound);
            _rawPower += 0.02 * (Power(sound) - _rawPower);
            lock (_hearing)
            {
                if (_useRaw && _pass != null) Take(sound, _rawGain, _pass);
                else Volatile.Read(ref second)?.Heard(sound);
            }
        }
        bool Compares() => _claude == null && _usualPower > Heard && speakers.AudioMeterInformation.MasterPeakValue > Playing;
        // Compares the two for a while, and keeps the better one.
        void TryRaw()
        {
            using MMDevice? microphone = Cable.Real(devices, DataFlow.Capture);
            if (microphone == null) return;
            string pair = microphone.ID + speakers.ID;
            long now = Environment.TickCount64;
            if (raw == null)
            {
                if (found == 0 && remover.Found) found = now;
                bool known = _rawBetter == microphone.ID;
                if (!known && !_loud) return;
                if (_tried == pair && !known || !known && (found == 0 || now - found < 12_000 || remover.Less > Fine)) return;
                _tried = pair;
                _rawPower = 0;
                Volatile.Write(ref second, new EchoRemover(_ => { }));
                try { raw = new RawMicrophone(microphone, HearRaw); }
                catch (Exception e)
                {
                    _rawBetter = null;
                    Volatile.Write(ref second, null);
                    Store.Log("No microphone without processing: " + e.Message);
                    return;
                }
                rawSince = now;
                loud = 0;
                return;
            }
            if (_useRaw)
            {
                if (!raw.Ended) return;
                lock (_hearing) { _useRaw = false; _remover = remover; }
                _rawBetter = null;
                return;
            }
            if (_loud) loud++;
            // Called twice a second. Turned down for a conversation, the music says nothing about which one is better.
            if (rawSince == 0 || loud < 40 && now - rawSince < 120_000 && !raw.Ended) return;
            rawSince = 0;
            if (loud < 40 && !raw.Ended)
            {
                _tried = null;
                _rawBetter = null;
                raw.Dispose();
                raw = null;
                Volatile.Write(ref second, null);
                return;
            }
            bool better = !raw.Ended && second!.Found && second.Less > remover.Less + Clearly;
            Store.Log(FormattableString.Invariant($"The speakers' sound is {second!.Less:F0} dB less in the microphone without processing, {remover.Less:F0} dB in the usual one, which is {10 * Math.Log10((_usualPower + 1) / (_rawPower + 1)):F0} dB louder; {(better ? "that one is used" : "the usual one is kept")}. Without processing {second.Fit()}"));
            if (better)
            {
                _rawBetter = microphone.ID;
                _rawGain = (float)Math.Clamp(Math.Sqrt((_usualPower + 1) / (_rawPower + 1)), 1, 30);
                lock (_hearing) { _useRaw = true; _remover = second; }
                return;
            }
            _rawBetter = null;
            raw.Dispose();
            Volatile.Write(ref second, null);
        }
        try
        {
            // Between two songs it goes on.
            while (!_stop && _wanted && Environment.TickCount64 - heard < Pause)
            {
                for (int i = 0; i < 25 && !_changed && loopback.Problem == null; i++) Thread.Sleep(20);
                bool changed = _changed;
                _changed = false;
                if (loopback.Problem is Exception e) throw e;
                if (remover.Silent) _silent = speakers.ID;
                else if (remover.Found) _silent = null;
                if (_claude != null || speakers.AudioMeterInformation.MasterPeakValue > Silent) heard = Environment.TickCount64;
                using MMDevice? now = Cable.Real(devices, DataFlow.Render);
                if (now?.ID != speakers.ID) { Quiet(Longest); return; }
                if (changed) Quiet(0);
                _loud = Compares();
                TryRaw();
            }
        }
        catch (Exception) when (_claude != null)
        {
            Quiet(Longest);
            throw;
        }
        finally
        {
            _loud = false;
            lock (_hearing) { _useRaw = false; _remover = null; }
            raw?.Dispose();
        }
    }

    public void Dispose()
    {
        _stop = true;
        _thread.Join(3_000);
    }
}
