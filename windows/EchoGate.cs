using System;

namespace HeyClaude;

/// <summary>
/// Lets nothing through while only the rest of the echo is left. A loud speaker next to the microphone
/// distorts, and no filter can take that out, but the user makes the rest several times louder than it usually is.
/// </summary>
sealed class EchoGate
{
    const float More = 5, Faint = 0.1f, Closed = 0.01f;
    const int Hold = 20;
    float _echo, _left, _usual = 1, _fitting = 1, _gain;
    int _above, _open;

    // The second way, for a laptop that changes the microphone's sound so much that the filter can't take anything
    // out: how loud it gets there, compared to what the speakers play. It needs no exact shape, only the loudness.
    const float Linger = 0.8f, Audible = 1e-4f;
    const float Louder = 5, Up = 0.2f, Down = 0.003f, WithUser = 0.004f, Good = 4;
    float _played, _reach = float.NaN, _taken, _rest;
    // The same for all that the microphone hears. While the filter looks at a wrong place, nothing is taken out, and the
    // whole echo is there: much louder than what is usually left of it, but no louder than it always is.
    float _heard, _whole = float.NaN, _missed, _all;

    /// <summary>The speakers have only just begun again, and it isn't clear yet that the filter still looks at the right place.</summary>
    public bool Unsure { get; set; }

    /// <summary>A voice stands out from the echo, although all in all it may not be louder.</summary>
    public bool Voice { get; set; }

    /// <summary>Whether that is only what the speakers play, by its loudness.</summary>
    bool Expected(float played)
    {
        _played = MathF.Max(played, Linger * _played);
        if (_played < Audible) return false;
        float ratio = 10 * MathF.Log10((_left + 1e-9f) / _played);
        if (float.IsNaN(_reach)) _reach = ratio;
        bool more = ratio > _reach + Louder;
        float all = 10 * MathF.Log10((_heard + 1e-9f) / _played);
        if (float.IsNaN(_whole)) _whole = all;
        if (_open == 0)
        {
            _missed = 0.9f * _missed + 0.1f * _left;
            _all = 0.9f * _all + 0.1f * _heard;
        }
        if (Unsure || _open == 0 && Lost) return ratio <= MathF.Max(_reach, _whole) + Louder;
        _whole += (all > _whole + Louder || _open > 0 ? WithUser : all > _whole ? Up : Down) * (all - _whole);
        // Follows the loudest moments of the echo. The user's voice hardly counts.
        _reach += (more || _open > 0 ? WithUser : ratio > _reach ? Up : Down) * (ratio - _reach);
        if (_open == 0)
        {
            _taken = 0.995f * _taken + 0.005f * _echo;
            _rest = 0.995f * _rest + 0.005f * _left;
        }
        // If the filter works, the first way hears the user better. But what is quieter than the usual rest is nobody.
        return !more && (_taken < Good * _rest || ratio < _reach + 1);
    }

    /// <summary>What came through just now was the echo, because it had moved.</summary>
    public void Close() => _above = _open = 0;

    /// <summary>The filter doesn't take out enough to tell the user from the rest by that.</summary>
    public bool Weak => Unsure || Lost || _taken < Good * _rest;

    /// <summary>The filter takes hardly anything out.</summary>
    public bool Lost => _missed > 0.4f * _all;

    /// <summary>The filter has just proven that it takes out the echo. What is left from now on can be the user.</summary>
    public void Fits()
    {
        _missed = 0;
        _usual = MathF.Min(_usual, _fitting);
    }

    public void Pass(short[] sound, float heard, float echo, float left, float played)
    {
        _echo = 0.7f * _echo + 0.3f * echo;
        _left = 0.7f * _left + 0.3f * left;
        _heard = 0.7f * _heard + 0.3f * heard;
        float ratio = _left / (_echo + 1e-9f);
        bool only = _echo > Faint * _left;
        bool expected = Expected(played);
        _above = Voice || !expected && (!only || ratio > More * _usual) ? _above + 1 : 0;
        if (_above >= 2) _open = Hold;
        else if (_open > 0) _open--;
        if (only) _usual = Math.Clamp(_open > 0 ? _usual * 1.002f : _usual + 0.05f * (ratio - _usual), 0.001f, 1);
        // What is usually left while the filter fits, for when it does so again.
        if (_open == 0 && !Lost) _fitting += 0.01f * (_usual - _fitting);
        float to = _open > 0 ? 1 : Closed, from = _gain;
        _gain = to;
        for (int i = 0; i < sound.Length; i++) sound[i] = (short)(sound[i] * (from + (to - from) * (i + 1) / sound.Length));
    }
}
