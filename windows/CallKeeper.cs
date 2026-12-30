using System;

namespace HeyClaude;

/// <summary>
/// Decides whether a call that has ended is started again. Claude ends calls by itself, and then it goes on right away.
/// After the user has hung up it doesn't, nor if it isn't clear who it was, and never before somebody has said the phrase
/// since the laptop was turned on or woke up. Times are in ms.
/// </summary>
sealed class CallKeeper
{
    /// <summary>Hanging up is seen in Claude's window up to this long after the click.</summary>
    const int Touch = 4_000;
    /// <summary>A call this short didn't really work, for example because a usage limit is reached.</summary>
    const int Short = 15_000, MostFailures = 3;
    static readonly int[] Waits = { 0, 3_000, 15_000 };

    bool _armed;
    long _touchedAt = long.MinValue / 2, _watchedAt = long.MinValue / 2, _startedAt;
    int _failures;

    /// <summary>A call that this keeps alive is open, or will be again.</summary>
    public bool Armed => _armed;

    /// <summary>Somebody said the phrase, and Claude listens.</summary>
    public void Phrase(long now) => (_armed, _failures, _startedAt) = (true, 0, now);

    /// <summary>The laptop slept or was locked, listening was turned off, or the phone answers now.</summary>
    public void Stop() => _armed = false;

    /// <summary>Call often: whether the user is clicking or typing in Claude's window right now.</summary>
    public void Watch(long now, bool usesClaude)
    {
        _watchedAt = now;
        if (usesClaude) _touchedAt = now;
    }

    /// <summary>Voice mode has closed. Returns in how many ms to start it again, or null not to.</summary>
    /// <param name="running">Claude's app is still there.</param>
    public int? Ended(long now, bool running, out string why)
    {
        if (!_armed) { why = "it wasn't started with the phrase"; return null; }
        bool sure = now - _watchedAt < 2_000;
        if (!running || !sure || now - _touchedAt < Touch)
        {
            _armed = false;
            why = !running ? "Claude was closed" : !sure ? "it isn't clear who ended it" : "the user hung up";
            return null;
        }
        return Again(now - _startedAt < Short, out why);
    }

    /// <summary>Starting it again didn't work.</summary>
    public int? Failed(out string why) => Again(true, out why);

    int? Again(bool failed, out string why)
    {
        _failures = failed ? _failures + 1 : 0;
        if (_failures >= MostFailures)
        {
            _armed = false;
            why = $"it didn't work {MostFailures} times in a row";
            return null;
        }
        why = "Claude ended it";
        return Waits[_failures];
    }

    /// <summary>It is open again.</summary>
    public void Started(long now) => _startedAt = now;
}
