using System;
using System.Collections.Generic;
using System.Linq;

namespace HeyClaude;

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
