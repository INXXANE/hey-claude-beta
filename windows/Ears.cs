using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace HeyClaude;

/// <summary>
/// Notices who is speaking near the laptop. It hears the microphone without the laptop's own sound, keeps at most a few
/// seconds of it in memory, and says after about 1.5 seconds of speech whose voice that is.
/// </summary>
sealed class Ears : IDisposable
{
    const int Rate = 16_000, First = Rate * 3 / 2, Full = Rate * 4;

    readonly People _people;
    readonly SpeechDetector _speech = new(0);
    readonly SpeakerModel _model = new();
    readonly List<short> _words = new();
    readonly object _modelLock = new();
    int _quiet, _busy;
    bool _told;
    volatile bool _closed;

    public Ears(People people) => _people = people;

    /// <summary>In dB. What is quieter isn't somebody speaking here.</summary>
    public float Floor { set => _speech.Floor = value; }

    /// <summary>Whether new voices get a profile of their own.</summary>
    public bool Learn { get; set; }

    /// <summary>Somebody has begun to speak, or has stopped. On the microphone's thread.</summary>
    public event Action<bool>? Speaking;
    /// <summary>Whose voice it is, once it can be told: a known one, or null for nobody known. False if that isn't clear.</summary>
    public event Action<Person?, bool>? Known;

    /// <summary>
    /// Claude is speaking. What is left of that in the microphone must not pass for somebody in the room.
    /// </summary>
    public bool Deaf { set => _deafUntil = value ? long.MaxValue : Environment.TickCount64 + Echo; }
    const int Echo = 400;
    long _deafUntil;

    public void Hear(short[] sound)
    {
        if (_closed) return;
        if (Environment.TickCount64 < Volatile.Read(ref _deafUntil))
        {
            if (_words.Count > 0 || _quiet > 0) Speaking?.Invoke(false);
            _words.Clear();
            (_quiet, _told) = (0, false);
            return;
        }
        if (_speech.Accept(sound))
        {
            if (_quiet != 0 || _words.Count == 0) Speaking?.Invoke(true);
            _quiet = 0;
            _words.AddRange(sound);
            if (_words.Count >= First && !_told) { _told = true; Ask(false); }
            // Somebody else may go on without a pause.
            if (_words.Count >= Full) { Ask(true); _words.Clear(); _told = true; }
            return;
        }
        if (_words.Count == 0 || (_quiet += sound.Length) < Rate / 2) return;
        Speaking?.Invoke(false);
        if (_words.Count >= First) Ask(true);
        _words.Clear();
        _told = false;
        _quiet = 0;
    }

    /// <param name="keep">All of it was heard, so it may be learned too.</param>
    void Ask(bool keep)
    {
        // A slow laptop leaves some out rather than falling behind.
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        short[] words = _words.ToArray();
        Task.Run(() =>
        {
            try
            {
                float[] voice;
                lock (_modelLock)
                {
                    if (_closed) return;
                    voice = _model.Describe(words);
                }
                var closest = _people.Closest(voice);
                Person? who = keep ? _people.Heard(voice, DateTime.UtcNow, Learn) : closest is { Alike: >= People.Same } c ? c.Person : null;
                Known?.Invoke(who, who != null || closest is null or { Alike: < People.Other });
            }
            catch (Exception e) { Store.Log("Whose voice it is: " + e.Message); }
            finally { Volatile.Write(ref _busy, 0); }
        });
    }

    /// <summary>What the user has said while training the phrase.</summary>
    public void Introduce(IReadOnlyList<short[]> pieces)
    {
        float loud = pieces.Max(Enroller.Level);
        short[] words = pieces.Where(p => Enroller.Level(p) > 0.15f * loud).SelectMany(p => p).ToArray();
        if (words.Length < First) return;
        float[] voice;
        lock (_modelLock)
        {
            if (_closed) return;
            voice = _model.Describe(words);
        }
        _people.Introduce(voice, DateTime.UtcNow);
    }

    /// <summary>For a voice that is only as long as the phrase, which says less.</summary>
    public (Person Person, float Alike)? Who(short[] words)
    {
        lock (_modelLock) return _closed || words.Length < Rate / 2 ? null : _people.Closest(_model.Describe(words));
    }

    public void Dispose()
    {
        _closed = true;
        _speech.Dispose();
        lock (_modelLock) _model.Dispose();
    }
}
