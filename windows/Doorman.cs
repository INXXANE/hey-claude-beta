using System;
using System.Collections.Generic;

namespace HeyClaude;

/// <summary>
/// Claude's microphone stays on during a call, and this decides what Claude hears: words that are meant for it, and
/// silence instead of everything else. If in doubt it holds words back, because a wrong hold costs a repeat, but a
/// wrong pass sends private speech away. The last seconds are kept in memory, never saved. Times are in ms.
/// </summary>
sealed class Doorman
{
    const int Rate = 16, Piece = 256;
    /// <summary>So long after Claude's answer the user can simply go on; in the first part without waiting for the voice check.</summary>
    public const int Reply = 8_000, AtOnce = 4_000;
    /// <summary>The phrase itself, and the breath before it, begin so long before it is recognized.</summary>
    const int Before = 1_600;
    /// <summary>What is kept while Claude connects, and while it isn't clear yet whose voice it is.</summary>
    const int MostKept = 20_000, MostUnsure = 3_000;
    const int Loud = 120;

    readonly object _lock = new();
    readonly Queue<short[]> _kept = new();
    readonly Action<string> _log;
    long _until = long.MinValue, _atOnce = long.MinValue, _heldFrom;
    bool _open, _connecting, _speaks, _allowed, _stranger, _call, _claude, _answered;
    int? _talker;
    /// <summary>Somebody without a profile, who has said the phrase. Everybody without one counts as this guest then.</summary>
    const int Guest = -1;
    /// <summary>Somebody with a profile that doesn't allow it.</summary>
    public const int Refused = -2;
    bool _asked, _guest;
    /// <summary>So many of the kept pieces are from before the one who speaks now, and still for Claude.</summary>
    int _owed;

    public Doorman(Action<string> log) => _log = log;

    /// <summary>Whether whose voice it is can be told at all. Otherwise only the time counts.</summary>
    public bool KnowsVoices { get; set; }

    /// <summary>What is said now gets to Claude.</summary>
    public bool Open { get { lock (_lock) return _open; } }

    /// <summary>What is said now is meant for Claude, also if it still has to wait.</summary>
    public bool Accepts { get { lock (_lock) return _speaks && (_open || _connecting) && !_stranger; } }

    /// <param name="owed">What was said for Claude before that still gets there.</param>
    void Shut(string why, bool owed = false)
    {
        if (_open) _log("Claude hears nothing any more: " + why);
        _open = _asked = _guest = false;
        _until = _atOnce = long.MinValue;
        if (!owed) _owed = 0;
        short[][] first = _kept.ToArray()[..Math.Min(_owed, _kept.Count)];
        _kept.Clear();
        foreach (short[] piece in first) _kept.Enqueue(piece);
    }

    /// <summary>The phrase was said, or a call is started again: from now on everything is for Claude.</summary>
    /// <param name="connecting">Claude can't hear yet, so the words wait.</param>
    /// <param name="again">Nobody has said anything yet, so there is nothing from before.</param>
    public void Phrase(long now, bool connecting, bool again = false)
    {
        lock (_lock)
        {
            if (again) _kept.Clear();
            Trim(Before);
            _connecting = connecting;
            _call = _stranger = false;
            _allowed = !again;
            _talker = null;
            _answered = false;
            _asked = !again;
            if (again) { _open = false; _until = now + Reply; return; }
            if (!_open) _log("Claude hears what is said now");
            _open = true;
            _until = now + Reply;
            _atOnce = now + Reply;
        }
    }

    /// <summary>What was said before Claude's microphone is even being filled.</summary>
    public void Keep(short[] sound)
    {
        lock (_lock)
        {
            for (int i = 0; i < sound.Length; i += Piece) _kept.Enqueue(sound[i..Math.Min(i + Piece, sound.Length)]);
            Trim(_connecting ? MostKept : MostUnsure);
        }
    }

    /// <summary>Claude's microphone is on.</summary>
    public void Connected(long now)
    {
        lock (_lock)
        {
            if (!_connecting) return;
            _connecting = false;
            _until = Math.Max(_until, now + Reply);
            _atOnce = Math.Max(_atOnce, now + AtOnce);
        }
    }

    /// <summary>The call is over, or couldn't be started.</summary>
    public void Ended()
    {
        lock (_lock)
        {
            _connecting = false;
            Shut("the call is over");
        }
    }

    /// <summary>Another app uses the microphone for a call.</summary>
    public void OtherCall(bool on)
    {
        lock (_lock)
        {
            if (on && !_call) Shut("another app is in a call");
            _call = on;
        }
    }

    public void ClaudeSpeaks(long now, bool speaks)
    {
        lock (_lock)
        {
            if (speaks && !_call)
            {
                _answered = true;
                _stranger = false;
                // The user can interrupt it, and answer.
                _until = Math.Max(_until, now + Reply);
                _atOnce = Math.Max(_atOnce, now + AtOnce);
            }
            _claude = speaks;
        }
    }

    /// <summary>Somebody in the room has begun or stopped to speak.</summary>
    public void Speaks(long now, bool speaks)
    {
        lock (_lock)
        {
            _speaks = speaks;
            if (!speaks)
            {
                // Claude may take a while to think, and the user to add something.
                if (_open && !_stranger) (_until, _atOnce) = (Math.Max(_until, now + Reply), Math.Max(_atOnce, now + AtOnce));
                _allowed = _stranger = false;
                return;
            }
            _heldFrom = now;
            if (_connecting && !KnowsVoices) _open = true;
            _owed = _open ? _kept.Count : 0;
            if (_call || now > _until || _connecting) return;
            // Later than that somebody else may be meant, so the words wait until the voice is known.
            if (now <= _atOnce || !KnowsVoices) { if (!_open) Let(now); }
            else _open = false;
        }
    }

    /// <summary>From where they began to speak, and the breath before it.</summary>
    void Let(long now)
    {
        _open = true;
        Trim((int)Math.Min(MostKept, now - _heldFrom + 600));
    }

    /// <summary>Whose voice it is.</summary>
    /// <param name="person">Null for somebody who isn't known.</param>
    /// <param name="sure">Otherwise it couldn't be told.</param>
    public void Voice(long now, int? person, bool sure)
    {
        lock (_lock)
        {
            if (!KnowsVoices || !_speaks || !sure) return;
            if (person == null && _asked) _guest = true;
            _asked = false;
            if (person == null && _guest) person = Guest;
            if (person is null or Refused || _talker != null && person != _talker && !_answered)
            {
                // Somebody else speaks, or answers the user before Claude does. Then they talk to each other.
                _stranger = true;
                Shut(person is null or Refused ? "that isn't a voice that may talk to it" : "two people talk to each other", true);
                return;
            }
            _allowed = true;
            if (!_open && !_call && _heldFrom <= _until) { _log($"Words were held back for {now - _heldFrom} ms, until the voice was known"); Let(now); }
            if (!_open) return;
            _talker = person;
            _answered = false;
        }
    }

    /// <summary>What the microphone hears goes in, and as much comes out: what Claude may hear, or silence.</summary>
    public short[] Pass(short[] sound, long now)
    {
        lock (_lock)
        {
            for (int i = 0; i < sound.Length; i += Piece) _kept.Enqueue(sound[i..Math.Min(i + Piece, sound.Length)]);
            if (_open && !_speaks && !_claude && now > _until) Shut("nobody has said anything to it for a while");
            var result = new short[sound.Length];
            if (!_open && _owed == 0 || _connecting)
            {
                Trim(_connecting ? MostKept : MostUnsure);
                return result;
            }
            int filled = 0;
            while (filled < result.Length && _kept.Count > 0 && (_open || _owed > 0))
            {
                short[] next = _kept.Peek();
                // Behind because of waiting: pauses are left out until it has caught up. The words keep their speed.
                if (_kept.Count * Piece > 2 * sound.Length + 100 * Rate && Quiet(next)) { Next(); continue; }
                if (next.Length > result.Length - filled) break;
                next.CopyTo(result, filled);
                filled += next.Length;
                Next();
            }
            return result;
        }
    }

    void Next()
    {
        _kept.Dequeue();
        if (_owed > 0) _owed--;
    }

    static bool Quiet(short[] piece)
    {
        double sum = 0;
        foreach (short s in piece) sum += (double)s * s;
        return sum < (double)Loud * Loud * piece.Length;
    }

    void Trim(int ms)
    {
        while (_kept.Count * Piece > ms * Rate) Next();
    }
}
