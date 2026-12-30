using System;

namespace HeyClaude;

/// <summary>
/// Takes what the speakers play out of what the microphone hears, so that Claude doesn't hear itself. The
/// same as in the phone app: a partitioned-block Kalman filter in the frequency domain that learns how
/// sound gets from the speakers to the microphone, and after it a gentle filter for what is left.
/// </summary>
sealed class EchoCanceller
{
    public const int Block = 256;
    const int Size = 2 * Block, Bins = Block + 1, Parts = 12, GiveUp = 30, KeepEvery = 30;
    const float Follow = 0.6f;
    const float Scale = 1 / 32768f, Tiny = 1e-10f, Stay = 0.998f, NoiseMemory = 0.8f, Leak = 0.1f, Floor = 0.1f, More = 3, Slow = 0.01f;
    static readonly float[] Window = Make(Size, i => MathF.Sin(MathF.PI * (i + 0.5f) / Size));

    readonly Fft _fft = new(Size);
    readonly float[][] _xr = Rows(0), _xi = Rows(0), _wr = Rows(0), _wi = Rows(0), _doubt = Rows(1);
    readonly float[] _noise = Make(Bins, _ => 1), _played = new float[Size], _re = new float[Size], _im = new float[Size];
    readonly float[] _yr = new float[Bins], _yi = new float[Bins], _er = new float[Bins], _ei = new float[Bins], _sum = new float[Bins];
    readonly float[] _left = new float[Bins], _total = new float[Bins], _overlap = new float[Block], _error = new float[Block], _lastError = new float[Block];
    readonly float[][] _keptR = Rows(0), _keptI = Rows(0), _oldR = Rows(0), _oldI = Rows(0);
    /// <summary>For every frequency how loud the speakers are now, and how much of that is still left after the filter.</summary>
    readonly float[] _near = new float[Bins], _rest = new float[Bins];
    float _step = 0.1f;
    int _newest, _worse, _since, _keeps;
    float _ratio = 1;
    float _heardPower, _leftPower, _match, _power, _usualPower;

    /// <summary>The power of the echo in the last block, and of what is left without it.</summary>
    public float Echo { get; private set; }
    public float Left { get; private set; }
    /// <summary>And of what the speakers played.</summary>
    public float Played { get; private set; }
    /// <summary>What the microphone heard more than is left; less than nothing if it got worse.</summary>
    public float Removed { get; private set; }
    /// <summary>The echo that the filter expected in the last block.</summary>
    public readonly float[] Expected = new float[Block];

    static float[] Make(int size, Func<int, float> value)
    {
        var a = new float[size];
        for (int i = 0; i < size; i++) a[i] = value(i);
        return a;
    }

    static float[][] Rows(float value)
    {
        var a = new float[Parts][];
        for (int i = 0; i < Parts; i++) a[i] = Make(Bins, _ => value);
        return a;
    }

    /// <summary><see cref="Block"/> samples of each that belong together. The result comes one block later.</summary>
    public void Process(ReadOnlySpan<short> mic, ReadOnlySpan<short> speaker, Span<short> result)
    {
        Array.Copy(_played, Block, _played, 0, Block);
        for (int i = 0; i < Block; i++) _played[Block + i] = speaker[i] * Scale;
        _newest = (_newest + Parts - 1) % Parts;
        Array.Copy(_played, _re, Size);
        Array.Clear(_im);
        _fft.Run(_re, _im, false);
        Array.Copy(_re, _xr[_newest], Bins);
        Array.Copy(_im, _xi[_newest], Bins);

        // What the microphone should hear of it.
        Array.Clear(_yr);
        Array.Clear(_yi);
        for (int p = 0; p < Parts; p++)
        {
            float[] a = _xr[(_newest + p) % Parts], b = _xi[(_newest + p) % Parts], c = _wr[p], d = _wi[p];
            for (int k = 0; k < Bins; k++)
            {
                _yr[k] += a[k] * c[k] - b[k] * d[k];
                _yi[k] += a[k] * d[k] + b[k] * c[k];
            }
        }
        Array.Copy(_yr, _re, Bins);
        Array.Copy(_yi, _im, Bins);
        Mirror();
        _fft.Run(_re, _im, true);
        Echo = Left = Played = 0;
        for (int i = Block; i < Size; i++) Played += _played[i] * _played[i];
        float heard = 0, gain = Loudness(mic);
        for (int i = 0; i < Block; i++)
        {
            float echo = Expected[i] = gain * _re[Block + i];
            _error[i] = mic[i] * Scale - echo;
            Echo += echo * echo;
            Left += _error[i] * _error[i];
            heard += mic[i] * Scale * mic[i] * Scale;
        }
        Removed = heard - Left;
        _heardPower = 0.8f * _heardPower + 0.2f * heard;
        _leftPower = 0.8f * _leftPower + 0.2f * Left;
        bool worse = _leftPower > _heardPower;

        // The spectrum of what doesn't fit.
        Array.Clear(_re);
        Array.Clear(_im);
        Array.Copy(_error, 0, _re, Block, Block);
        _fft.Run(_re, _im, false);
        Array.Copy(_re, _er, Bins);
        Array.Copy(_im, _ei, Bins);
        for (int k = 0; k < Bins; k++)
        {
            _yr[k] *= gain;
            _yi[k] *= gain;
        }
        Learn();
        if (worse)
        {
            // What it has learned doesn't fit, for example after a single long tone. Then the microphone's own sound is better.
            for (int i = 0; i < Block; i++) _error[i] = mic[i] * Scale;
            Array.Clear(_yr);
            Array.Clear(_yi);
        }
        Keep();
        _worse = _leftPower > 1.5f * _heardPower ? _worse + 1 : 0;
        if (_worse >= GiveUp) Forget();
        Clean(result);
    }

    /// <summary>
    /// Many speakers keep changing how loud they are, to protect themselves and to sound fuller. That is too quick
    /// for the filter. So this finds out for every block how loud the echo is compared to what the filter expects.
    /// </summary>
    float Loudness(ReadOnlySpan<short> mic)
    {
        float match = 0, power = 0;
        for (int i = 0; i < Block; i++)
        {
            match += _re[Block + i] * mic[i] * Scale;
            power += _re[Block + i] * _re[Block + i];
        }
        _match = Follow * _match + (1 - Follow) * match;
        _power = Follow * _power + (1 - Follow) * power;
        _usualPower = 0.99f * _usualPower + 0.01f * power;
        // In a quiet moment there is nothing to compare.
        float some = 0.05f * _usualPower + 1e-7f;
        return Math.Clamp((_match + some) / (_power + some), 0.25f, 2);
    }

    /// <summary>Now and then remembers what it has learned, while that works.</summary>
    void Keep()
    {
        float ratio = _leftPower / (_heardPower + 1e-9f);
        _ratio += 0.02f * (ratio - _ratio);
        if (++_since < KeepEvery || ratio > 1.2f * _ratio) return;
        _since = 0;
        // The one from the last time has proved itself if it still works as well as ever.
        float now = MathF.Max(ratio, _ratio);
        if (_keeps > 0 && now <= 2 * _best)
        {
            _best = MathF.Max(now, 0.01f);
            for (int p = 0; p < Parts; p++)
            {
                _keptR[p].CopyTo(_goodR[p], 0);
                _keptI[p].CopyTo(_goodI[p], 0);
            }
            _good = true;
        }
        else _best = MathF.Min(1, 1.03f * _best);
        // The one before is surely from before the sound moved.
        for (int p = 0; p < Parts; p++)
        {
            (_oldR[p], _keptR[p]) = (_keptR[p], _oldR[p]);
            (_oldI[p], _keptI[p]) = (_keptI[p], _oldI[p]);
            _wr[p].CopyTo(_keptR[p], 0);
            _wi[p].CopyTo(_keptI[p], 0);
        }
        _keeps++;
    }

    /// <summary>Back to what it knew before the sound moved, because since then it has learned something wrong.</summary>
    public void Restore()
    {
        if (_keeps < 2) return;
        for (int p = 0; p < Parts; p++)
        {
            _oldR[p].CopyTo(_wr[p], 0);
            _oldI[p].CopyTo(_wi[p], 0);
        }
        _since = 0;
        _worse = 0;
    }

    // The filter from when it worked best. A wrong place spoils the newer ones within seconds.
    readonly float[][] _goodR = Rows(0), _goodI = Rows(0);
    float _best = 1;
    bool _good;

    /// <summary>A second one that knows the same room, to try another place with.</summary>
    public EchoCanceller Twin()
    {
        var twin = new EchoCanceller();
        for (int p = 0; p < Parts; p++)
        {
            (_good ? _goodR[p] : _wr[p]).CopyTo(twin._wr[p], 0);
            (_good ? _goodI[p] : _wi[p]).CopyTo(twin._wi[p], 0);
            _doubt[p].CopyTo(twin._doubt[p], 0);
        }
        for (int p = 0; p < Parts && _good; p++)
        {
            _goodR[p].CopyTo(twin._goodR[p], 0);
            _goodI[p].CopyTo(twin._goodI[p], 0);
        }
        (twin._good, twin._best) = (_good, _best);
        _noise.CopyTo(twin._noise, 0);
        _rest.CopyTo(twin._rest, 0);
        return twin;
    }

    void Forget()
    {
        _worse = _keeps = 0;
        for (int p = 0; p < Parts; p++)
        {
            Array.Clear(_wr[p]);
            Array.Clear(_wi[p]);
            Array.Fill(_doubt[p], 1);
        }
        Array.Fill(_noise, 1);
    }

    void Learn()
    {
        Array.Clear(_sum);
        for (int p = 0; p < Parts; p++)
        {
            float[] a = _xr[(_newest + p) % Parts], b = _xi[(_newest + p) % Parts], d = _doubt[p];
            for (int k = 0; k < Bins; k++) _sum[k] += (a[k] * a[k] + b[k] * b[k]) * d[k];
        }
        for (int k = 0; k < Bins; k++)
        {
            _noise[k] = NoiseMemory * _noise[k] + (1 - NoiseMemory) * (_er[k] * _er[k] + _ei[k] * _ei[k]);
            _sum[k] = 0.5f * _sum[k] + _noise[k] + Tiny;
        }
        for (int p = 0; p < Parts; p++)
        {
            float[] a = _xr[(_newest + p) % Parts], b = _xi[(_newest + p) % Parts], doubt = _doubt[p], wr = _wr[p], wi = _wi[p];
            Array.Clear(_re);
            Array.Clear(_im);
            for (int k = 0; k < Bins; k++)
            {
                float step = doubt[k] / _sum[k];
                _re[k] = step * (a[k] * _er[k] + b[k] * _ei[k]);
                _im[k] = step * (a[k] * _ei[k] - b[k] * _er[k]);
                float power = a[k] * a[k] + b[k] * b[k], w = wr[k] * wr[k] + wi[k] * wi[k];
                doubt[k] = Stay * Stay * MathF.Max(0, 1 - 0.5f * step * power) * doubt[k] + (1 - Stay * Stay) * w + 1e-9f;
            }
            // The echo of one partition is only one block long.
            Mirror();
            _fft.Run(_re, _im, true);
            Array.Clear(_re, Block, Block);
            Array.Clear(_im);
            _fft.Run(_re, _im, false);
            for (int k = 0; k < Bins; k++)
            {
                wr[k] = Stay * (wr[k] + _re[k]);
                wi[k] = Stay * (wi[k] + _im[k]);
            }
        }
    }

    /// <summary>
    /// Turns down frequencies in which mostly the rest of the echo is left. How much that is comes from the filter,
    /// and from how loud the speakers are: that also works where the exact shape of the echo can't be known, because the
    /// delay isn't steady or the laptop changes the microphone's sound.
    /// </summary>
    void Clean(Span<short> result)
    {
        for (int i = 0; i < Block; i++)
        {
            _re[i] = _lastError[i] * Window[i];
            _re[Block + i] = _error[i] * Window[Block + i];
        }
        Array.Copy(_error, _lastError, Block);
        Array.Clear(_im);
        _fft.Run(_re, _im, false);
        _step = MathF.Max(Slow, _step * 0.99f);
        float[] xr = _xr[(_newest + 1) % Parts], xi = _xi[(_newest + 1) % Parts];
        for (int k = 0; k < Bins; k++)
        {
            float echo = _yr[k] * _yr[k] + _yi[k] * _yi[k], now = _re[k] * _re[k] + _im[k] * _im[k];
            _total[k] = 0.6f * _total[k] + 0.4f * now;
            _near[k] = 0.6f * _near[k] + 0.4f * (xr[k] * xr[k] + xi[k] * xi[k]);
            float rest = 0;
            if (_near[k] > 1e-6f)
            {
                // The middle of what is usually left. The user's words are too short to change it much.
                if (_rest[k] == 0) _rest[k] = _total[k] / _near[k];
                _rest[k] *= _total[k] > _rest[k] * _near[k] ? 1 + _step : 1 / (1 + _step);
                rest = More * _rest[k] * _near[k];
            }
            _left[k] = 0.6f * _left[k] + 0.4f * MathF.Max(Leak * echo, rest);
            float gain = MathF.Max(Floor, MathF.Sqrt(MathF.Max(0, 1 - _left[k] / (_total[k] + Tiny))));
            _re[k] *= gain;
            _im[k] *= gain;
        }
        Mirror();
        _fft.Run(_re, _im, true);
        for (int i = 0; i < Block; i++)
        {
            result[i] = (short)Math.Clamp((_overlap[i] + _re[i] * Window[i]) / Scale, -32768, 32767);
            _overlap[i] = _re[Block + i] * Window[Block + i];
        }
    }

    void Mirror()
    {
        _im[0] = _im[Block] = 0;
        for (int k = 1; k < Block; k++)
        {
            _re[Size - k] = _re[k];
            _im[Size - k] = -_im[k];
        }
    }
}
