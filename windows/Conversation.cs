using System;
using System.Linq;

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
