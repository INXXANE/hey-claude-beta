using System;
using System.Collections.Generic;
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
    const float OverMusic = 0.04f;
    readonly MusicTap _music = new();
    DateTime _nearAt;

    public void EndEcho() => _echo.Dispose();

    readonly SoundWatch _sound;
    readonly Queue<float> _levels = new();
    readonly object _linkLock = new();
    volatile PeerLink? _link;
    string _linkCode = "";

    public event Action? Changed;
    /// <summary>A short message for the user.</summary>
    public event Action<string>? Notice;
    public event Action? VoiceStarted;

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
        _blockerCheck = new Timer(_ => CheckBlocker(), null, 1000, 1000);
    }

    public string Status =>
        _enroller != null ? "Learning your voice"
        : !_on ? "Off"
        : _problem != null ? _problem
        : _locked ? "Paused while the laptop is locked"
        : _starting ? "Opening voice mode…"
        : _link?.Calibrating == true ? "Comparing the microphones"
        : _blocker == "Claude" ? "Claude is listening"
        : _blocker != null ? $"Paused during a call ({_blocker})"
        : "Listening for “Hey Claude”";

    public void ApplySettings()
    {
        _detector.Threshold = _settings.Threshold;
        _detector.VoiceThreshold = _settings.VoiceThreshold;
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
        if (!on) CancelTraining();
        UpdateMicrophone();
    }

    public void SetLocked(bool locked)
    {
        _locked = locked;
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
            OpenVoice(level);
            return;
        }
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
                if (_blocker != null || _starting || !_on || DateTime.UtcNow < _quietUntil)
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
                // Music hides a part of the voice, so then a little less of a match is enough.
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
                if (hit && !comparing)
                {
                    _starting = true;
                    Store.Log(FormattableString.Invariant($"Heard the phrase (model {_detector.Score:F2}, voice {_detector.VoiceScore:F2})"));
                }
            }
        }
        if (trained != null)
        {
            // Not from here: this runs on the microphone's own thread.
            Task.Run(() =>
            {
                try { _voices.Trained(trained); }
                catch (Exception e) { NotSaved(e); }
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

    /// <summary>Starts Claude's voice mode, as the phrase does. Call off the UI thread.</summary>
    /// <param name="level">How loud the phrase was, or 0 without one.</param>
    public void OpenVoice(float level = 0)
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
                conversation?.Started();
                conversation = null;
            }
            switch (result)
            {
                case ClaudeApp.Outcome.Started: VoiceStarted?.Invoke(); break;
                case ClaudeApp.Outcome.NotRunning: Notice?.Invoke("I couldn't open the Claude app."); break;
                case ClaudeApp.Outcome.NoButton: Notice?.Invoke("I couldn't find Claude's voice button. Is Claude signed in, with a chat open?"); break;
                case ClaudeApp.Outcome.Failed: Notice?.Invoke("Claude's voice mode didn't start."); break;
            }
        }
        finally
        {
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
        _echo.Dispose();
        _blockerCheck.Dispose();
        lock (_linkLock) { _linkCode = ""; _link?.Dispose(); _link = null; }
        _music.Dispose();
        _mic.Dispose();
        lock (_lock) _detector.Dispose();
    }
}
