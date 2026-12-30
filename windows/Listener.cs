using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace HeyClaude;

/// <summary>Ties microphone, detection and the Claude app together. Raises <see cref="Changed"/> from any thread.</summary>
sealed class Listener : IDisposable
{
    public const int Takes = 10;
    const int CooldownSeconds = 4;

    readonly Settings _settings;
    readonly VoiceStore _voices;
    readonly Detector _detector = new();
    readonly Microphone _mic;
    readonly Timer _blockerCheck;
    readonly object _lock = new();
    Enroller? _enroller;
    DateTime _quietUntil;
    bool _needsReset;
    volatile string? _blocker, _problem;
    volatile bool _on, _locked, _starting;
    readonly EchoGuard _echo;
    /// <summary>
    /// Music hides a part of the voice. In a test with music twice as loud as the user the phrase still got 0.35 to 0.5,
    /// music alone at most 0.24, and an hour of other people talking less than 0.35.
    /// </summary>
    const float OverMusic = 0.2f;
    readonly MusicTap _music = new();
    DateTime _nearAt;

    public void EndEcho() => _echo.Dispose();

    readonly SoundWatch _sound;
    /// <summary>The voices that this laptop can tell apart.</summary>
    public People People { get; } = new(System.IO.Path.Combine(Store.Folder, "voices.json"));
    readonly Ears _ears;
    readonly Lazy<Recognizer> _recognizer = new(() => new Recognizer());
    /// <summary>The last seconds, only in memory: from the pause before the phrase on.</summary>
    readonly Queue<short[]> _lately = new();
    const int Kept = 50, AfterName = 20, PauseChunks = 5;
    /// <summary>After "Claude", the words around it are read first. So many pieces are still to come.</summary>
    int _reading;
    /// <summary>What is said while training, only in memory and only until it is over.</summary>
    readonly List<short[]> _training = new();
    bool _readingInCall, _readingGreeted;
    float _readingLevel;
    volatile bool _claudeSpeaks;
    /// <summary>Who has said the phrase last, as far as that can be told.</summary>
    public string LastVoice { get; private set; } = "";
    readonly Queue<float> _levels = new();
    readonly object _linkLock = new();
    volatile PeerLink? _link;
    string _linkCode = "";

    public event Action? Changed;
    /// <summary>A short message for the user.</summary>
    public event Action<string>? Notice;

    public bool On => _on;
    public bool Trained { get; private set; }
    public bool Training => _enroller != null;
    public int TakesDone { get; private set; }
    public bool LastTakeRejected { get; private set; }
    /// <summary>The names of the other devices that are there right now.</summary>
    public IReadOnlyList<string> Peers { get; private set; } = Array.Empty<string>();
    /// <summary>How comparing the microphones is going, when it was started here.</summary>
    public PeerLink.CalibrationState? Calibration { get; private set; }
    /// <summary>How close the last sound was to triggering: 1 means it does.</summary>
    public float Closeness { get; private set; }

    public Listener(Settings settings)
    {
        _settings = settings;
        _voices = new VoiceStore(settings.DeviceId);
        _voices.Changed += () => { LoadVoice(); _link?.VoiceChanged(); Changed?.Invoke(); };
        _mic = new Microphone(chunk => _music.Hear(chunk, OnChunk), p => { _problem = p; Changed?.Invoke(); });
        ApplySettings();
        LoadVoice();
        _echo = new EchoGuard(settings, _music);
        _sound = new SoundWatch(settings, _echo, _music);
        _ears = new Ears(People) { Learn = settings.LearnVoices };
        _ears.Speaking += on => _echo.Door.Speaks(Environment.TickCount64, on);
        _ears.Known += (who, sure) => _echo.Door.Voice(Environment.TickCount64, who is null or { Name: "" } ? null : who.Allowed ? who.Id : Doorman.Refused, sure);
        People.Changed += () => { KnowVoices(); Changed?.Invoke(); };
        KnowVoices();
        _sound.ClaudeSpeaks += on => { _claudeSpeaks = on; _ears.Deaf = on; };
        _music.Clean += chunk =>
        {
            if (_enroller == null && (_echo.AlwaysOn && (_starting || _blocker == "Claude") || _settings.LearnVoices)) _ears.Hear(chunk);
        };
        _blockerCheck = new Timer(_ => CheckBlocker(), null, 1000, 1000);
    }

    void KnowVoices() => _echo.Door.KnowsVoices = People.AnyNamed;

    /// <summary>The call is open, and the microphone stays on in it. So the phrase counts there too.</summary>
    bool InCall => _blocker == "Claude" && _echo.AlwaysOn;

    public string Status =>
        _enroller != null ? "Learning your voice"
        : !_on ? "Off"
        : _problem != null ? _problem
        : _locked ? "Paused while the laptop is locked"
        : _starting ? "Opening voice mode…"
        : _link?.Calibrating == true ? "Comparing the microphones"
        : _blocker == "Claude" ? InCall && !_echo.Door.Open ? "In a call. Claude hears nothing until you say “Claude”" : "Claude is listening"
        : _blocker != null ? $"Paused during a call ({_blocker})"
        : "Listening for “Hey Claude”" + (_settings.LearnVoices ? ", and learning new voices" : "");

    public void ApplySettings()
    {
        _detector.Threshold = _settings.Threshold;
        _detector.VoiceThreshold = _settings.VoiceThreshold;
        if (_ears != null) _ears.Learn = _settings.LearnVoices;
    }

    void LoadVoice()
    {
        List<float[]> templates = _voices.Book.Templates;
        lock (_lock) _detector.Voice = templates.Count > 0 ? new VoiceMatcher(templates) : null;
        Trained = templates.Count > 0;
    }

    public void SetOn(bool on)
    {
        _on = on;
        _echo.Listening = on;
        if (!on) _sound.DontKeep();
        if (!on) CancelTraining();
        UpdateMicrophone();
    }

    public void SetLocked(bool locked)
    {
        _locked = locked;
        if (locked) _sound.DontKeep();
        if (locked) CancelTraining();
        UpdateMicrophone();
    }

    /// <summary>Uses the network only while the option is on and the laptop is listening.</summary>
    public void UpdateLink()
    {
        Task.Run(() =>
        {
            lock (_linkLock)
            {
                string code = _settings.LinkOn && _on && !_locked ? _settings.LinkCode : "";
                if (code == _linkCode) return;
                _linkCode = code;
                PeerLink? old = _link;
                _link = null;
                old?.Dispose();
                Peers = Array.Empty<string>();
                Calibration = null;
                if (code != "") _link = Connect(code);
            }
            Changed?.Invoke();
        });
    }

    PeerLink Connect(string code)
    {
        // What a closed link still has to say doesn't matter any more.
        void IfCurrent(Action change)
        {
            if (_linkCode != code) return;
            change();
            Changed?.Invoke();
        }
        return new PeerLink(LinkCodec.KeyFrom(code), new Device(_settings.DeviceId, DeviceKind.Laptop, Environment.MachineName),
            _settings.LinkAdjust, new PeerLink.Hooks
            {
                Book = () => _voices.Book,
                Merge = _voices.Merge,
                OnPeers = names => IfCurrent(() => Peers = names),
                OnCalibration = state => IfCurrent(() => Calibration = state),
                OnAdjust = value => { _settings.LinkAdjust = value; _settings.Save(); },
                Log = Store.Log,
            });
    }

    public void Calibrate() => _link?.Calibrate();

    public void StopCalibration()
    {
        _link?.StopCalibration();
        Calibration = null;
        Changed?.Invoke();
    }

    /// <summary>Whether this laptop should answer, or another device because it heard the phrase louder.</summary>
    bool ShouldAnswer(float level)
    {
        PeerLink? link = _link;
        if (link == null) return true;
        bool answer = link.Ask(level);
        Store.Log($"{(answer ? "This laptop answers" : "Another device answers")}: {link.Summary()}");
        return answer;
    }

    void HeardPhrase(float level)
    {
        Changed?.Invoke();
        if (ShouldAnswer(level))
        {
            OpenVoice(level, true);
            return;
        }
        // The other one can't connect while a call is open here.
        _sound.DontKeep();
        _echo.Door.Ended();
        _quietUntil = DateTime.UtcNow.AddSeconds(2);
        _starting = false;
        Changed?.Invoke();
    }

    void UpdateMicrophone()
    {
        UpdateLink();
        if ((_on && !_locked) || _enroller != null)
        {
            _needsReset = true;
            _music.Wanted = true;
            _mic.Start();
        }
        else
        {
            _mic.Stop();
            _music.Wanted = false;
            Closeness = 0;
        }
        Changed?.Invoke();
    }

    public void StartTraining()
    {
        lock (_lock)
        {
            _detector.Reset();
            _enroller = new Enroller(_detector.Features);
            _training.Clear();
            TakesDone = 0;
            LastTakeRejected = false;
        }
        UpdateMicrophone();
    }

    public void CancelTraining()
    {
        lock (_lock)
        {
            if (_enroller == null) return;
            _enroller = null;
            _needsReset = true;
        }
        UpdateMicrophone();
    }

    public void ForgetVoice()
    {
        try { _voices.Clear(); }
        catch (Exception e) { NotSaved(e); }
    }

    void NotSaved(Exception e)
    {
        Store.Log("Voice training not saved: " + e.Message);
        Notice?.Invoke("Your voice training couldn't be saved.");
    }

    void CheckBlocker()
    {
        if (!_on || _locked) return;
        string? now = MicrophoneUse.Blocker();
        People.Tidy(DateTime.UtcNow);
        if (_echo.AlwaysOn) _echo.Door.OtherCall(now != null && MicrophoneUse.Blocker(calls: true) != null);
        if (now == _blocker) return;
        _blocker = now;
        _needsReset = true;
        // Leave a little time after Claude stops, so its last words can't wake it again.
        if (now == null) _quietUntil = DateTime.UtcNow.AddSeconds(1);
        Changed?.Invoke();
    }

    void OnChunk(short[] chunk)
    {
        bool hit = false;
        List<float[]>? trained = null;
        float level = 0;
        PeerLink? link = _link;
        bool comparing = link?.Calibrating == true, asked = comparing && link!.Asked();
        lock (_lock)
        {
            if (_enroller != null)
            {
                Enroller.Result r = _enroller.Accept(chunk);
                if (_training.Count < 500) _training.Add((short[])chunk.Clone());
                if (r == Enroller.Result.None) return;
                TakesDone = _enroller.Templates.Count;
                LastTakeRejected = r == Enroller.Result.Rejected;
                if (TakesDone >= Takes)
                {
                    trained = _enroller.Templates;
                    _enroller = null;
                    _needsReset = true;
                    _quietUntil = DateTime.UtcNow.AddSeconds(2);
                }
            }
            else
            {
                Remember(chunk);
                if (_starting && _music.Claude == null) _echo.Door.Keep(chunk);
                if (_reading > 0)
                {
                    // "Hey Claude" is often heard as a name a moment before it is heard as the phrase. Then nothing has to be read.
                    if (_readingInCall || !_detector.Process(chunk)) { Read(chunk); return; }
                    Store.Log(FormattableString.Invariant($"Heard the phrase after all (model {_detector.Score:F2}, voice {_detector.VoiceScore:F2})"));
                    _reading = 0;
                    _needsReset = true;
                    float loudness = _readingLevel;
                    Task.Run(() => HeardPhrase(loudness));
                    return;
                }
                if (_blocker != null && !InCall || _starting || !_on || DateTime.UtcNow < _quietUntil)
                {
                    _needsReset = true;
                    Closeness = 0;
                    return;
                }
                if (_needsReset)
                {
                    _detector.Reset();
                    _needsReset = false;
                }
                _levels.Enqueue(Enroller.Level(chunk));
                while (_levels.Count > 15) _levels.Dequeue();
                _detector.VoiceThreshold = _settings.VoiceThreshold - (_music.Loud ? OverMusic : 0);
                hit = _detector.Process(chunk);
                Closeness = Math.Max(_detector.Score / _detector.Threshold,
                    _detector.Voice == null ? 0 : _detector.VoiceScore / _detector.VoiceThreshold);
                if (hit || asked) level = Loudness.Level(_levels);
                if (!hit && Closeness > 0.85f && DateTime.UtcNow > _nearAt)
                {
                    // If the user says that it missed them, this shows whether it was close.
                    _nearAt = DateTime.UtcNow.AddSeconds(10);
                    Store.Log(FormattableString.Invariant($"Almost the phrase (model {_detector.Score:F2} of {_detector.Threshold:F2}, voice {_detector.VoiceScore:F2} of {_detector.VoiceThreshold:F2})"));
                }
                bool name = !hit && !comparing && _detector.Name && !(_claudeSpeaks && _detector.GreetScore < Detector.GreetThreshold);
                if ((hit || name) && !comparing && !MayStart()) hit = name = false;
                if (InCall && (hit || name))
                {
                    Store.Log(FormattableString.Invariant($"Heard the phrase in the call (model {_detector.Score:F2}, voice {_detector.VoiceScore:F2}, name {_detector.NameScore:F2}, greeting {_detector.GreetScore:F2})"));
                    _echo.Door.Phrase(Environment.TickCount64, false);
                    var talk = new Conversation(Loudness.Level(_levels));
                    talk.Started();
                    _sound.Begin(talk);
                    _quietUntil = DateTime.UtcNow.AddSeconds(1);
                    // Only for the log: how the words alone would have decided.
                    if (name) (_reading, _readingInCall, _readingGreeted) = (AfterName, true, _detector.GreetScore >= Detector.GreetThreshold);
                    return;
                }
                if (name)
                {
                    Store.Log(FormattableString.Invariant($"Heard “Claude” (name {_detector.NameScore:F2}, greeting {_detector.GreetScore:F2})"));
                    _readingLevel = Loudness.Level(_levels);
                    (_reading, _readingInCall, _readingGreeted) = (AfterName, false, _detector.GreetScore >= Detector.GreetThreshold);
                    Hold();
                    return;
                }
                if (hit && !comparing)
                {
                    Hold();
                    Store.Log(FormattableString.Invariant($"Heard the phrase (model {_detector.Score:F2}, voice {_detector.VoiceScore:F2})"));
                }
            }
        }
        if (trained != null)
        {
            // Not from here: this runs on the microphone's own thread.
            Task.Run(() =>
            {
                try { _voices.Trained(trained); _ears.Introduce(_training); }
                catch (Exception e) { NotSaved(e); }
                _training.Clear();
                UpdateMicrophone();
            });
            return;
        }
        if (comparing)
        {
            if (hit || asked) link!.Heard(level);
            return;
        }
        if (Training) Changed?.Invoke();
        if (hit) Task.Run(() => HeardPhrase(level));
    }

    /// <summary>What is said from now on, and just before, waits until Claude can hear it.</summary>
    void Hold()
    {
        _starting = true;
        if (!_echo.AlwaysOn) return;
        // Somebody much quieter is further away, or a singer.
        _ears.Floor = Loudness.Level(_levels) - 15;
        _echo.Need();
        _echo.Door.Phrase(Environment.TickCount64, true);
        if (_music.Claude == null) foreach (short[] piece in _lately) _echo.Door.Keep(piece);
    }

    void Remember(short[] chunk)
    {
        _lately.Enqueue((short[])chunk.Clone());
        while (_lately.Count > Kept) _lately.Dequeue();
    }

    /// <summary>Who has said the phrase, and whether they may. It is short, so only a clear case is refused.</summary>
    bool MayStart()
    {
        if (!People.AnyNamed) return true;
        short[] said = _lately.TakeLast(16).SelectMany(c => c).ToArray();
        if (_ears.Who(said) is not var (person, alike)) return true;
        LastVoice = alike < People.Other ? "" : person.Label;
        bool stranger = alike >= People.Same ? !person.Allowed || person.Name == "" : alike < 0.1f;
        Store.Log(FormattableString.Invariant($"The phrase sounds like {(person.Name == "" ? "a voice without a name" : "voice " + person.Id)} ({alike:F2})"));
        if (!_settings.OnlyKnown || !stranger) return true;
        Store.Log("Not opened: that voice may not start Claude");
        return false;
    }

    /// <summary>After "Claude": waits for a pause or a few more words, and then reads them.</summary>
    void Read(short[] chunk)
    {
        float loud = _lately.Max(Enroller.Level);
        bool pause = _reading < AfterName - PauseChunks && _lately.TakeLast(PauseChunks).All(c => Enroller.Level(c) < 0.12f * loud);
        if (--_reading > 0 && !pause) return;
        _reading = 0;
        _needsReset = true;
        // From the last pause before the name on.
        short[][] all = _lately.ToArray();
        int first = Math.Max(0, all.Length - AfterName - 12);
        while (first > 0 && Enroller.Level(all[first]) > 0.12f * loud) first--;
        short[] words = all[first..].SelectMany(c => c).ToArray();
        bool inCall = _readingInCall, greeted = _readingGreeted;
        float level = _readingLevel;
        Task.Run(() =>
        {
            bool to = true;
            try
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                to = Address.ToClaude(_recognizer.Value.Read(words), greeted);
                Store.Log($"The words around “Claude” sound like talking {(to ? "to" : "about")} it{(inCall ? ", which decides nothing in a call" : "")}; {words.Length / 16} ms of sound read in {clock.ElapsedMilliseconds} ms");
            }
            catch (Exception e) { Store.Log("Reading the words: " + e.Message); }
            if (inCall) return;
            if (to) { HeardPhrase(level); return; }
            _echo.Door.Ended();
            _starting = false;
            Changed?.Invoke();
        });
    }

    /// <summary>Starts Claude's voice mode, as the phrase does. Call off the UI thread.</summary>
    /// <param name="level">How loud the phrase was, or 0 without one.</param>
    /// <param name="phrase">Somebody has said the phrase. Only then the call is started again when Claude ends it.</param>
    public void OpenVoice(float level = 0, bool phrase = false)
    {
        _starting = true;
        Changed?.Invoke();
        Conversation? conversation = null;
        try
        {
            if (MicrophoneUse.Blocker() is string app)
            {
                Store.Log("Not opened: " + app + " is using the microphone");
                return;
            }
            _echo.Need();
            if (_settings.TakeTurns) _sound.Begin(conversation = new Conversation(level));
            ClaudeApp.Outcome result;
            // In a new call the user speaks first. In one that is open, Claude may be about to answer, so there it's shorter.
            using (new Hush(1_200)) result = ClaudeApp.StartVoice();
            Store.Log("Result: " + result);
            if (result is ClaudeApp.Outcome.Started or ClaudeApp.Outcome.AlreadyOn)
            {
                if (phrase) _sound.Keep();
                conversation?.Started();
                conversation = null;
            }
            switch (result)
            {
                case ClaudeApp.Outcome.NotRunning: Notice?.Invoke("I couldn't open the Claude app."); break;
                case ClaudeApp.Outcome.NoButton: Notice?.Invoke("I couldn't find Claude's voice button. Is Claude signed in, with a chat open?"); break;
                case ClaudeApp.Outcome.Failed: Notice?.Invoke("Claude's voice mode didn't start."); break;
            }
        }
        finally
        {
            if (conversation != null) _echo.Door.Ended();
            conversation?.Failed();
            _quietUntil = DateTime.UtcNow.AddSeconds(CooldownSeconds);
            _starting = false;
            CheckBlocker();
            Changed?.Invoke();
        }
    }

    public void Dispose()
    {
        _sound.Dispose();
        _ears.Dispose();
        if (_recognizer.IsValueCreated) _recognizer.Value.Dispose();
        _echo.Dispose();
        _blockerCheck.Dispose();
        lock (_linkLock) { _linkCode = ""; _link?.Dispose(); _link = null; }
        _music.Dispose();
        _mic.Dispose();
        lock (_lock) _detector.Dispose();
    }
}
