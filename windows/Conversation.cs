using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace HeyClaude;

/// <summary>One "Hey Claude": say with <see cref="Started"/> or <see cref="Failed"/> whether Claude opened.</summary>
/// <param name="phrase">How loud the phrase was, in dB, or 0. The user goes on about as loudly.</param>
sealed class Conversation(float phrase)
{
    public float Phrase => phrase;
    public bool? Open { get; private set; }
    public void Started() => Open = true;
    public void Failed() => Open ??= false;
}

/// <summary>
/// Turns other sound down while the user and Claude talk. From "Hey Claude" it stays quiet until both have
/// been silent for a while; then Claude's microphone is turned off and the sound comes back. Outside of
/// that it is quiet whenever Claude speaks by itself, or the user speaks while Claude's microphone is on.
/// When Claude speaks by itself its microphone also comes on again, if it was this app that turned it off. Claude's
/// sound for that stays, because muting it would also mute what Claude says.
/// </summary>
sealed class SoundWatch : IDisposable
{
    int Pause => _settings.Silence * 1_000;
    /// <summary>Longer than the sound that Claude makes when the user hangs up.</summary>
    const int LongSound = 1_500;

    /// <summary>A pause this long means that Claude has said all, if nobody can answer any more.</summary>
    const int Finished = 1_000;

    readonly Settings _settings;
    readonly Thread _thread;
    Conversation? _next;
    volatile bool _stop;
    float _phrase = 62;

    /// <summary>This app has turned Claude's microphone off, not the user, who may want it to stay off.</summary>
    bool _mutedHere;

    /// <summary>The user has ended the last conversation by hand. Then nothing waits for more words.</summary>
    bool _byHand;
    /// <summary>Until then Claude's sound is the one for the button that the user has pressed.</summary>
    long _calm;

    readonly EchoGuard _echo;
    readonly MusicTap _music;

    public SoundWatch(Settings settings, EchoGuard echo, MusicTap music)
    {
        _music = music;
        _settings = settings;
        _echo = echo;
        _thread = new Thread(Run) { IsBackground = true, Name = "sound" };
        _thread.Start();
    }

    public void Begin(Conversation conversation) => Interlocked.Exchange(ref _next, conversation);

    void Run()
    {
        string? last = null;
        while (!_stop)
        {
            try
            {
                using var sound = new OtherSound();
                try
                {
                    // Volumes that couldn't be given back: this app was stopped in the middle, or the other one was closed.
                    sound.ReadClosed();
                    sound.Restore();
                    Watch(sound);
                }
                finally { sound.Restore(); }
            }
            catch (Exception e)
            {
                if (e.Message != last) Store.Log("Sound: " + e.Message);
                last = e.Message;
                Thread.Sleep(1_000);
            }
        }
    }

    void Watch(OtherSound sound)
    {
        // Claude can keep the microphone open after its button has turned it off.
        bool quiet = false, wasOpen = false, muted = false, repaired = false, other = false;
        long began = 0, spoke = 0, nextLook = 0, nextRepair = 0, micSeen = 0, nextButton = 0;
        int seenOn = 0;
        var claude = new Queue<bool>();
        Speech? user = null;
        try
        {
            while (!_stop)
            {
                Thread.Sleep(50);
                long now = Environment.TickCount64;
                void Converse(Conversation talk, bool byItself)
                {
                    user?.Dispose();
                    user = null;
                    // If Claude is still in the middle of a sentence, the sound waits for that.
                    quiet = !Talk(sound, talk, byItself);
                    spoke = Environment.TickCount64;
                    // Otherwise nobody would notice that the user speaks, if voice mode opened after all.
                    muted = talk.Open == true;
                    claude.Clear();
                    // What Claude said before that has nothing to do with the sound it makes now, for example for hanging up.
                    began = 0;
                    nextLook = 0;
                }
                if (Interlocked.Exchange(ref _next, null) is Conversation next)
                {
                    Converse(next, false);
                    continue;
                }
                if (!_settings.TakeTurns)
                {
                    user?.Dispose();
                    user = null;
                    if (quiet) sound.Restore();
                    quiet = false;
                    Thread.Sleep(500);
                    continue;
                }
                if (now >= nextLook)
                {
                    nextLook = now + (quiet ? 500 : 1_000);
                    if (quiet) sound.Lower(); else sound.FindClaude();
                    if (quiet)
                    {
                        // The user hangs up while Claude speaks by itself, for example.
                        ClaudeApp.Voice voice = ClaudeApp.VoiceNow();
                        if (voice == ClaudeApp.Voice.Closed && wasOpen)
                        {
                            Store.Log("Voice mode was closed by hand");
                            wasOpen = _mutedHere = quiet = false;
                            _calm = now + 3_000;
                            sound.Restore();
                        }
                        else if (voice != ClaudeApp.Voice.Unknown) wasOpen = voice != ClaudeApp.Voice.Closed;
                    }
                    else wasOpen = false;
                    bool listens = sound.ClaudeListens() != null;
                    if (!listens) muted = other = false;
                    // Also if its button is off, because the user can turn that on at any time. Without this Claude would hear silence.
                    else _echo.Need();
                    // Claude goes on recording with its microphone off, so only the button shows that it's on again.
                    // Without this look nothing would ever turn it off after that.
                    if (listens && muted && now >= nextButton)
                    {
                        seenOn = ClaudeApp.VoiceNow() == ClaudeApp.Voice.On ? seenOn + 1 : 0;
                        nextButton = now + 1_500;
                        if (seenOn >= 2) muted = false;
                    }
                    if (!muted) seenOn = 0;
                    if (listens && !muted)
                    {
                        micSeen = now;
                        _mutedHere = false;
                        if (!other)
                        {
                            // The user has turned it on by hand. Anything but voice mode, such as dictation, is left alone.
                            other = ClaudeApp.VoiceIsOpen() != true;
                            if (!other)
                            {
                                Store.Log("Claude's microphone was turned on by hand");
                                var talk = new Conversation(0);
                                talk.Started();
                                Converse(talk, false);
                                continue;
                            }
                        }
                        user ??= new Speech(_music, _phrase, 12);
                    }
                    else if (now - micSeen > 5_000)
                    {
                        user?.Dispose();
                        user = null;
                    }
                }
                if (!quiet && now >= nextRepair)
                {
                    nextRepair = now + 3_000;
                    // Only what an earlier run has left, not what is muted right now.
                    repaired = repaired || Hush.Repair(sound);
                    sound.Restore();
                }
                // A short sound isn't speech, only a notification.
                claude.Enqueue(sound.Claude() > Turns.ClaudeSpeaks);
                while (claude.Count > 10) claude.Dequeue();
                bool speaks = claude.Count(x => x) >= 5, userSpeaks = !speaks && user?.Speaking(now) == true;
                if (!claude.Contains(true)) began = 0;
                if (speaks && !quiet)
                {
                    if (began == 0)
                    {
                        // Claude also makes a sound when voice mode ends. That is no reason to turn the music down.
                        began = now;
                        bool? open = ClaudeApp.VoiceIsOpen();
                        if (open == false)
                        {
                            // It can still read something out.
                            began += 1_000;
                            _mutedHere = false;
                            Store.Log("Claude makes a sound, but its voice mode is closed");
                        }
                        if (open == true && now > _calm) began -= LongSound;
                    }
                    if (now - began < LongSound) continue;
                }
                if (speaks || userSpeaks)
                {
                    spoke = now;
                    if (!quiet)
                    {
                        _byHand = false;
                        Store.Log(speaks ? "Claude speaks by itself" : "The user speaks to Claude");
                        sound.Lower();
                        quiet = true;
                    }
                    if (!speaks || !_mutedHere) continue;
                    // So that the user can simply answer.
                    _mutedHere = false;
                    _echo.Need();
                    ClaudeApp.Outcome on = ClaudeApp.ListenAgain();
                    Store.Log("Microphone on again: " + on);
                    // Also if it was on already: this app has to turn it off again after that.
                    if (on is not (ClaudeApp.Outcome.Started or ClaudeApp.Outcome.AlreadyOn)) continue;
                    var talk = new Conversation(0);
                    talk.Started();
                    Converse(talk, true);
                }
                else if (quiet && now - spoke > (_byHand ? Finished : Pause))
                {
                    sound.Restore();
                    quiet = false;
                }
            }
        }
        finally { user?.Dispose(); }
    }

    /// <summary>A conversation from the phrase to its end. True if the sound is back already.</summary>
    /// <param name="byItself">Claude began it, not the user.</param>
    bool Talk(OtherSound sound, Conversation talk, bool byItself)
    {
        _mutedHere = _byHand = false;
        sound.Lower();
        while (talk.Open == null && !_stop) Thread.Sleep(50);
        if (talk.Open != true)
        {
            sound.Restore();
            return true;
        }
        if (talk.Phrase > 0) _phrase = talk.Phrase;
        using var user = new Speech(_music, _phrase, 15);
        var turns = new Turns(Environment.TickCount64, byItself);
        long micSeen = 0, nextLook = 0, nextNote = 0, nextButton = 0;
        bool wasOn = false, back = false;
        ClaudeApp.Voice seen = ClaudeApp.Voice.Unknown;
        // Whether Claude made a sound, in the last two seconds.
        var loud = new Queue<bool>();
        while (!_stop)
        {
            Thread.Sleep(50);
            long now = Environment.TickCount64;
            // The phrase again, in the middle of it: that only goes on.
            if (Interlocked.Exchange(ref _next, null) != null) turns = new Turns(now);
            if (now >= nextLook)
            {
                nextLook = now + 500;
                if (back) sound.FindClaude();
                else sound.Lower(); // also what has started playing since
                // Claude can let go of the microphone for a moment between two turns. On some laptops
                // Windows never says that it has it; then only the silence ends the conversation.
                string? where = sound.ClaudeListens();
                _echo.Need();
                if (where != null)
                {
                    if (micSeen == 0) Store.Log("Claude has the microphone, says " + where);
                    micSeen = now;
                }
                else if (micSeen != 0 && now - micSeen > 5_000)
                {
                    Store.Log("Conversation over: Claude's microphone is off");
                    sound.Restore();
                    return true;
                }
            }
            float claude = sound.Claude();
            loud.Enqueue(claude > Turns.ClaudeSpeaks);
            while (loud.Count > 40) loud.Dequeue();
            // The buttons say at once that the user has hung up or turned the microphone off. Twice the same, because they can change for a moment.
            if (now >= nextButton)
            {
                ClaudeApp.Voice before = seen;
                seen = ClaudeApp.VoiceNow();
                nextButton = Environment.TickCount64 + (seen is ClaudeApp.Voice.Muted or ClaudeApp.Voice.Closed ? 150 : 400);
                if (seen == ClaudeApp.Voice.On) wasOn = true;
                if (wasOn && seen == before && seen != ClaudeApp.Voice.On && seen != ClaudeApp.Voice.Unknown)
                {
                    _byHand = true;
                    _calm = now + 3_000;
                    // With its microphone off, Claude can go on speaking. What it plays for the button is short.
                    bool goesOn = seen == ClaudeApp.Voice.Muted && loud.Take(20).Count(x => x) >= 10 && loud.Skip(20).Count(x => x) >= 5;
                    Store.Log($"Conversation over: {(seen == ClaudeApp.Voice.Muted ? "the microphone was turned off" : "voice mode was closed")} by hand{(goesOn ? ", and Claude still speaks" : "")}");
                    if (!goesOn) sound.Restore();
                    return !goesOn;
                }
            }
            if (ClaudeApp.Testing && now >= nextNote)
            {
                nextNote = now + 1_000;
                Store.Log(FormattableString.Invariant($"user {user.Describe()}, Claude {claude:F4}"));
            }
            turns.Silence = Pause; // the user can move the slider meanwhile
            if (!turns.Over(now, user.Speaking(now), claude))
            {
                if (turns.Calm(now) == back) continue;
                back = !back;
                Store.Log(back ? "The sound comes back, and Claude goes on listening" : claude > Turns.ClaudeSpeaks ? "Claude goes on speaking" : "The user goes on speaking");
                // A singer must not pass for the user.
                user.Quieter = back ? 12 : 15;
                if (back) sound.Restore(); else sound.Lower();
                continue;
            }
            string why = $"{turns.Describe(now)}, user {user.Describe()}";
            // Together with the microphone, which takes a second to turn off.
            sound.Restore();
            bool off;
            // Short, because Claude may say something right after that.
            using (new Hush(400)) off = ClaudeApp.StopListening();
            // If Claude has only talked to itself, the next word must not start that again.
            _mutedHere = off && !turns.Alone;
            Store.Log($"Conversation over: {why}; microphone off: {off}");
            return true;
        }
        return true;
    }

    public void Dispose()
    {
        _stop = true;
        _thread.Join(3_000);
    }
}

/// <summary>Decides when a conversation is over, from whether the user speaks and how loud Claude is, 0 to 1.</summary>
sealed class Turns
{
    /// <summary>After Claude's answer, time to reply. After the user's words, Claude may take longer to think.</summary>
    public const int AfterClaude = 3_000, AfterUser = 45_000, AtFirst = 10_000, Echo = 700;
    /// <summary>Of sound in all. Claude's chime at the beginning is shorter.</summary>
    const int Answer = 1_500;
    public const float ClaudeSpeaks = 0.004f;

    readonly long _begin;
    long _last, _claudeAt = long.MinValue / 2, _userAt = long.MinValue / 2;
    int _patience = AtFirst;
    long _before, _claudeSound;
    readonly bool _byItself;

    // With speakers Claude can hear itself and answer that, on and on, without anybody else there.
    const int MostAlone = 3, NewAnswer = 1_500;
    int _alone;

    /// <summary>
    /// The silence after an answer while both talk to each other, until the microphone goes off. The other sound
    /// comes back sooner, after <see cref="Silence"/>, so that waiting for nothing costs little.
    /// </summary>
    public const int InTalk = 15_000;
    // A short word from the user with a short answer to it is most likely the end: "Okay, thanks."
    const int Word = 300, Short = 1_500, ShortAnswer = 4_000;
    int _turns;
    bool _counted;
    long _userFrom, _claudeFrom;

    /// <summary>The user talks to Claude, and that didn't sound like the end.</summary>
    public bool Active => _turns > 0 && (_userAt - _userFrom >= Short || _claudeAt - _claudeFrom >= ShortAnswer);

    /// <summary>What the user has chosen instead of <see cref="AfterClaude"/>. The first words get at least as long.</summary>
    public int Silence { get; set; } = AfterClaude;

    /// <param name="byItself">Claude began to speak without being asked.</param>
    public Turns(long now, bool byItself = false)
    {
        _begin = _last = _before = now;
        _byItself = byItself;
        _alone = byItself ? 0 : int.MinValue;
    }

    /// <summary>Claude has begun to speak again and again, and nobody has answered.</summary>
    public bool Alone => _alone > MostAlone;

    /// <summary>Call about 20 times a second.</summary>
    public bool Over(long now, bool userSpeaks, float claude)
    {
        if (claude > ClaudeSpeaks)
        {
            if (_alone >= 0 && now - _claudeAt > NewAnswer) _alone++;
            if (_claudeAt < _userAt || _claudeAt < _begin) _claudeFrom = now;
            _last = _claudeAt = now;
            _claudeSound += Math.Min(now - _before, 100);
            // The user may take a moment for the first words. If Claude answers, they were only not heard here.
            _patience = _byItself || _userAt >= _begin || _claudeSound > Answer ? AfterClaude : AtFirst;
        }
        // Claude's last word is still coming back through the microphone.
        else if (userSpeaks && now - _claudeAt >= Echo)
        {
            if (_userAt < _claudeAt || _userAt < _begin) (_userFrom, _counted) = (now, false);
            _last = _userAt = now;
            if (!_counted && now - _userFrom >= Word) (_turns, _counted) = (_turns + 1, true);
            _patience = AfterUser;
            _alone = int.MinValue;
        }
        _before = now;
        return Alone || now - _last > (_patience == AfterClaude ? Active ? Math.Max(InTalk, Silence) : Silence : Math.Max(_patience, Silence));
    }

    /// <summary>Whether other sound may play for now, although the microphone is still on.</summary>
    public bool Calm(long now) => _patience == AfterClaude && now - _last > Silence;

    public string Describe(long now)
    {
        string Ago(long at) => at < _begin ? "never" : FormattableString.Invariant($"{(now - at) / 1000.0:F1} s ago");
        return $"Claude spoke {Ago(_claudeAt)}, the user {Ago(_userAt)}, {_turns} turns{(Active ? ", active" : "")}{(Alone ? ", Claude talks to itself" : "")}";
    }
}

/// <summary>
/// Hears whether the user is speaking, with the Silero voice detector. It listens next to Claude, on the
/// same microphone, but without what this laptop plays: a song must not pass for the user. Nothing is kept.
/// </summary>
sealed class Speech : IDisposable
{
    readonly SpeechDetector _detector;
    readonly MusicTap _music;
    /// <summary>Its own, only while this app doesn't listen for the phrase.</summary>
    Microphone? _microphone;
    long _spokeAt = long.MinValue / 2, _soundAt = Environment.TickCount64;

    /// <param name="quieter">Speech this many dB quieter than the phrase is a song or somebody further away.</param>
    public Speech(MusicTap music, float phrase, float quieter)
    {
        _detector = new SpeechDetector(phrase - quieter);
        _phrase = phrase;
        _music = music;
        _music.Clean += Hear;
        ChooseMicrophone();
    }

    readonly float _phrase;
    public float Quieter { set => _detector.Floor = _phrase - value; }

    void Hear(short[] chunk)
    {
        long now = Environment.TickCount64;
        Volatile.Write(ref _soundAt, now);
        if (_detector.Accept(chunk)) Volatile.Write(ref _spokeAt, now);
    }

    /// <summary>The user can turn listening for the phrase off and on in the middle of a conversation.</summary>
    void ChooseMicrophone()
    {
        if (_music.Running == (_microphone == null)) return;
        if (_microphone != null)
        {
            _microphone.Dispose();
            _microphone = null;
            return;
        }
        _microphone = new Microphone(Hear, _ => { });
        _microphone.Start();
    }

    /// <summary>Without any sound from the microphone the user may be speaking, so assume that for a while.</summary>
    public bool Speaking(long now)
    {
        ChooseMicrophone();
        return now - Volatile.Read(ref _spokeAt) < 200 || now - Volatile.Read(ref _soundAt) is > 3_000 and < 3_200;
    }

    public string Describe() => _detector.Describe();

    public void Dispose()
    {
        _music.Clean -= Hear;
        _microphone?.Dispose();
        _detector.Dispose();
    }
}

/// <summary>Finds speech in 16 kHz sound, however quiet the microphone is.</summary>
sealed class SpeechDetector : IDisposable
{
    const int Window = 512, Context = 64, Enough = 3;

    readonly InferenceSession _model;
    readonly float[] _input = new float[Context + Window];
    volatile float _floor;
    public float Floor { set => _floor = value; }
    readonly Queue<bool> _recent = new();
    readonly object _lock = new();
    DenseTensor<float> _state = new(new[] { 2, 1, 128 });
    int _filled;
    float _loudest, _surest;
    bool _closed;

    /// <param name="floor">In dB. What is quieter doesn't count.</param>
    public SpeechDetector(float floor)
    {
        _floor = floor;
        using var options = new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1 };
        _model = new InferenceSession(Model.ReadResource("silero_vad.onnx"), options);
    }

    /// <summary>True if there was speech in the last quarter of a second.</summary>
    public bool Accept(short[] sound)
    {
        lock (_lock)
        {
            if (_closed) return false;
            foreach (short s in sound)
            {
                _input[Context + _filled++] = s / 32768f;
                if (_filled < Window) continue;
                _filled = 0;
                Hear();
            }
            return _recent.Count(x => x) >= Enough;
        }
    }

    void Hear()
    {
        double sum = 0;
        for (int i = Context; i < _input.Length; i++) sum += (double)_input[i] * _input[i];
        float level = 20 * MathF.Log10(MathF.Max(MathF.Sqrt((float)(sum / Window)) * 32768, 1));
        using var result = _model.Run(new[]
        {
            NamedOnnxValue.CreateFromTensor("input", new DenseTensor<float>(_input, new[] { 1, _input.Length })),
            NamedOnnxValue.CreateFromTensor("state", _state),
            NamedOnnxValue.CreateFromTensor("sr", new DenseTensor<long>(new[] { 16000L }, ReadOnlySpan<int>.Empty)),
        });
        float sure = result.First(r => r.Name == "output").AsEnumerable<float>().First();
        _state = result.First(r => r.Name == "stateN").AsTensor<float>().ToDenseTensor();
        Array.Copy(_input, Window, _input, 0, Context);
        _recent.Enqueue(sure > 0.5f && level > _floor);
        while (_recent.Count > 8) _recent.Dequeue();
        _loudest = MathF.Max(level, _loudest * 0.98f);
        _surest = MathF.Max(sure, _surest * 0.98f);
    }

    /// <summary>For the log: the last seconds, without anything that was said.</summary>
    public string Describe()
    {
        lock (_lock) return FormattableString.Invariant($"{_loudest:F0} dB of {_floor:F0}, speech {_surest:F2}");
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _closed = true;
            _model.Dispose();
        }
    }
}

/// <summary>Turns down every app except Claude, and gives each its own volume back.</summary>
sealed class OtherSound : IDisposable
{
    const float Quiet = 0.15f;
    static string FilePath => Path.Combine(Store.Folder, "volumes.json");

    readonly MMDeviceEnumerator _devices = new();
    readonly List<AudioSessionControl> _claude = new();
    /// <summary>The volumes before, by the name Windows remembers them under.</summary>
    readonly Dictionary<string, float> _before = new();

    static bool IsClaude(AudioSessionControl s) => NameOf(s).Equals(ClaudeApp.ProcessName, StringComparison.OrdinalIgnoreCase);

    static string NameOf(AudioSessionControl s)
    {
        try
        {
            using Process p = Process.GetProcessById((int)s.GetProcessID);
            return p.ProcessName;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return ""; }
    }

    IEnumerable<AudioSessionControl> Sessions()
    {
        foreach (MMDevice device in _devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            SessionCollection all = device.AudioSessionManager.Sessions;
            for (int i = 0; i < all.Count; i++) yield return all[i];
        }
    }

    public List<AudioSessionControl> ClaudeSessions() => Sessions().Where(IsClaude).ToList();

    HashSet<string> _playing = new();

    public void FindClaude()
    {
        _claude.Clear();
        _claude.AddRange(Sessions().Where(IsClaude));
    }

    public void Lower()
    {
        _claude.Clear();
        bool news = false;
        var playing = new HashSet<string>();
        var now = new List<(AudioSessionControl, float)>();
        foreach (AudioSessionControl s in Sessions())
        {
            if (IsClaude(s)) { _claude.Add(s); continue; }
            // Not this app's own chime. A second download can be called "HeyClaude(2)", so the name says nothing.
            if (s.IsSystemSoundsSession || s.GetProcessID == Environment.ProcessId || ClaudeApp.Testing && NameOf(s) == "python") continue; // python: the user in the test
            if (s.State == AudioSessionState.AudioSessionStateActive) playing.Add(NameOf(s));
            string id = s.GetSessionIdentifier;
            if (!_before.TryGetValue(id, out float before))
            {
                _before[id] = before = s.SimpleAudioVolume.Volume;
                news = true;
            }
            if (s.SimpleAudioVolume.Volume > before * Quiet + 0.005f && now.All(n => n.Item1 != s)) now.Add((s, before * Quiet));
        }
        // This app only changes volumes. If something is paused, the log shows when.
        foreach (string name in _playing.Except(playing)) Store.Log(name + " stopped playing by itself");
        _playing = playing;
        // Windows remembers these volumes, so they must come back even if this app is stopped halfway.
        if (news) File.WriteAllText(FilePath, JsonSerializer.Serialize(_before));
        Fade(now);
        if (now.Count > 0)
            Store.Log("Turned down: " + string.Join(", ", now.Select(n => FormattableString.Invariant(
                $"{NameOf(n.Item1)} to {n.Item1.SimpleAudioVolume.Volume:F2}{(n.Item1.State == AudioSessionState.AudioSessionStateActive ? " (playing)" : "")}"))));
        else if (news) Store.Log("Nothing to turn down");
    }

    /// <summary>
    /// Windows keeps the quiet volume of an app that was closed meanwhile, for when it plays again.
    /// Such apps stay in the file until they are seen again.
    /// </summary>
    public void Restore()
    {
        try
        {
            _playing = new();
            int all = _before.Count;
            if (all == 0) return;
            var back = new List<(AudioSessionControl, float)>();
            var seen = new HashSet<string>();
            foreach (AudioSessionControl s in Sessions())
            {
                string id = s.GetSessionIdentifier;
                if (!_before.TryGetValue(id, out float before)) continue;
                seen.Add(id);
                // Unless the user has moved it meanwhile.
                if (Math.Abs(s.SimpleAudioVolume.Volume - before * Quiet) < 0.02f) back.Add((s, before));
            }
            Fade(back);
            foreach (string id in seen) _before.Remove(id);
            if (seen.Count > 0) Store.Log($"Volume back for {seen.Count} of {all}");
            if (_before.Count == 0) File.Delete(FilePath);
            else if (seen.Count > 0) File.WriteAllText(FilePath, JsonSerializer.Serialize(_before));
        }
        catch (Exception e) { Store.Log("Volume not restored: " + e.Message); }
    }

    public void ReadClosed()
    {
        if (!File.Exists(FilePath)) return;
        foreach (var (id, volume) in JsonSerializer.Deserialize<Dictionary<string, float>>(File.ReadAllText(FilePath))!) _before[id] = volume;
    }

    static void Fade(List<(AudioSessionControl Session, float To)> all)
    {
        if (all.Count == 0) return;
        float[] from = all.Select(a => a.Session.SimpleAudioVolume.Volume).ToArray();
        const int steps = 8;
        for (int step = 1; step <= steps; step++)
        {
            for (int i = 0; i < all.Count; i++)
                all[i].Session.SimpleAudioVolume.Volume = from[i] + (all[i].To - from[i]) * step / steps;
            Thread.Sleep(20);
        }
    }

    /// <summary>How loud Claude is speaking.</summary>
    public float Claude() => _claude.Count == 0 ? 0 : _claude.Max(s => s.AudioMeterInformation.MasterPeakValue);

    /// <summary>What says that Claude is recording: Windows' privacy list or its sound sessions. Null if neither does.</summary>
    public string? ClaudeListens()
    {
        if (ClaudeApp.Testing && Environment.GetEnvironmentVariable("HEYCLAUDE_TEST_HIDE_MICROPHONE") == "1") return null;
        if (MicrophoneUse.Blocker() == "Claude") return "the privacy list";
        foreach (MMDevice device in _devices.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
        {
            SessionCollection all = device.AudioSessionManager.Sessions;
            for (int i = 0; i < all.Count; i++)
                if (all[i].State == AudioSessionState.AudioSessionStateActive && IsClaude(all[i])) return "its sound session on " + device.FriendlyName;
        }
        return null;
    }

    /// <summary>For the build's own test: every app that plays something, and its volume.</summary>
    public static string Describe()
    {
        using var sound = new OtherSound();
        return string.Join("\n", sound.Sessions().Select(s => FormattableString.Invariant($"{NameOf(s)}={s.SimpleAudioVolume.Volume:F2}{(s.SimpleAudioVolume.Mute ? " muted" : "")}")));
    }

    public void Dispose()
    {
        _devices.Dispose();
    }
}
