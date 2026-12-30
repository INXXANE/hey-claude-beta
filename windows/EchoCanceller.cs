using System;
using System.Collections.Generic;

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

/// <summary>Finds by how much the sound of the microphone and that of the speakers are shifted.</summary>
sealed class EchoDelay
{
    /// <summary>Two seconds of sound, and as much space for the shift.</summary>
    public const int Size = 65_536;
    const float Sure = 12;
    /// <summary>
    /// An echo can't come long before its sound, apart from what the two devices' buffers differ. Music and words
    /// repeat themselves, so a place outside of this is only a repetition.
    /// </summary>
    const int Soonest = -4_800, Latest = 24_000;
    readonly Fft _fft = new(Size);
    readonly float[] _crossR = new float[Size], _crossI = new float[Size], _nowR = new float[Size], _nowI = new float[Size];
    bool _known;

    /// <summary>Half of <see cref="Size"/> of each. The shift in samples once it's sure; positive if the microphone is later.</summary>
    public double? Find(short[] mic, short[] speaker)
    {
        if (!Compare(mic, speaker)) return null;
        for (int k = 0; k < Size; k++)
        {
            _crossR[k] = 0.7f * _crossR[k] + _nowR[k];
            _crossI[k] = 0.7f * _crossI[k] + _nowI[k];
        }
        return Peak((float[])_crossR.Clone(), (float[])_crossI.Clone(), Soonest, Latest);
    }

    /// <summary>
    /// How many samples later the echo comes than at the first call since <see cref="Reset"/>. The whole pattern
    /// of the room is compared, because its strongest single echo can be another one each time.
    /// </summary>
    public double? Moved(short[] mic, short[] speaker)
    {
        if (!Compare(mic, speaker)) return null;
        if (!_known)
        {
            _known = true;
            _nowR.CopyTo(_crossR, 0);
            _nowI.CopyTo(_crossI, 0);
            return 0;
        }
        float[] r = new float[Size], i = new float[Size];
        for (int k = 0; k < Size; k++)
        {
            r[k] = _nowR[k] * _crossR[k] + _nowI[k] * _crossI[k];
            i[k] = _nowI[k] * _crossR[k] - _nowR[k] * _crossI[k];
        }
        return Peak(r, i);
    }

    /// <summary>False if nothing is played, or the microphone gives nothing at all.</summary>
    bool Compare(short[] mic, short[] speaker)
    {
        int n = Size / 2;
        float[] ar = new float[Size], ai = new float[Size], br = new float[Size], bi = new float[Size];
        float loudest = 0, heard = 0;
        for (int i = 0; i < n; i++)
        {
            ar[i] = mic[i] / 32768f;
            br[i] = speaker[i] / 32768f;
            loudest = MathF.Max(loudest, MathF.Abs(br[i]));
            heard = MathF.Max(heard, MathF.Abs(ar[i]));
        }
        if (loudest < 0.002f || heard == 0) return false;
        _fft.Run(ar, ai, false);
        _fft.Run(br, bi, false);
        for (int k = 0; k < Size; k++)
        {
            float r = ar[k] * br[k] + ai[k] * bi[k], i = ai[k] * br[k] - ar[k] * bi[k];
            // Every frequency counts the same, which makes the peak sharp.
            float size = MathF.Sqrt(r * r + i * i) + 1e-9f;
            _nowR[k] = r / size;
            _nowI[k] = i / size;
        }
        return true;
    }

    double? Peak(float[] r, float[] i, int from = -Size / 2, int to = Size / 2)
    {
        _fft.Run(r, i, true);
        int best = 0;
        double sum = 0;
        for (int k = 0; k < Size; k++)
        {
            sum += r[k] * r[k];
            int shift = k < Size / 2 ? k : k - Size;
            if (shift >= from && shift <= to && MathF.Abs(r[k]) > MathF.Abs(r[best])) best = k;
        }
        if (sum == 0 || MathF.Abs(r[best]) < Sure * Math.Sqrt(sum / Size)) return null;
        // The top of the curve through the peak and its neighbours.
        double a = MathF.Abs(r[(best + Size - 1) % Size]), b = MathF.Abs(r[best]), c = MathF.Abs(r[(best + 1) % Size]), bend = a - 2 * b + c;
        return (best < Size / 2 ? best : best - Size) + (bend < 0 ? 0.5 * (a - c) / bend : 0);
    }

    public void Reset()
    {
        Array.Clear(_crossR);
        Array.Clear(_crossI);
        _known = false;
    }
}

/// <summary>
/// Notices within a fraction of a second when the echo comes earlier or later than the filter expects. Bluetooth
/// speakers play on their own clock and catch up now and then, and a millisecond is enough to make the filter useless.
/// </summary>
sealed class EchoTracker
{
    const int Size = 2_048, Every = 2, Far = 800, Near = 8;
    const float Sure = 5, Better = 1.4f, Clear = 3.5f, Worth = 0.85f, Spread = 0.04f;
    static readonly float[] Window = MakeWindow();
    readonly Fft _fft = new(Size);
    readonly float[] _mic = new float[Size], _echo = new float[Size];
    readonly float[] _ar = new float[Size], _ai = new float[Size], _br = new float[Size], _bi = new float[Size];
    int _blocks, _filled;
    float _other;

    static float[] MakeWindow()
    {
        var w = new float[Size];
        for (int i = 0; i < Size; i++) w[i] = 0.5f - 0.5f * MathF.Cos(2 * MathF.PI * i / Size);
        return w;
    }

    /// <summary>By how many samples the echo is later than expected, or null if that can't be said now.</summary>
    public float? Hear(short[] mic, float[] expected)
    {
        int n = mic.Length;
        Array.Copy(_mic, n, _mic, 0, Size - n);
        Array.Copy(_echo, n, _echo, 0, Size - n);
        for (int i = 0; i < n; i++)
        {
            _mic[Size - n + i] = mic[i] / 32768f;
            _echo[Size - n + i] = expected[i];
        }
        _filled = Math.Min(Size, _filled + n);
        if (_filled < Size || ++_blocks % Every != 0) return null;
        for (int i = 0; i < Size; i++)
        {
            _ar[i] = _mic[i] * Window[i];
            _br[i] = _echo[i] * Window[i];
        }
        Array.Clear(_ai);
        Array.Clear(_bi);
        _fft.Run(_ar, _ai, false);
        _fft.Run(_br, _bi, false);
        float mean = 0;
        for (int k = 0; k < Size; k++) mean += _br[k] * _br[k] + _bi[k] * _bi[k];
        mean /= Size;
        if (mean < 1e-6f) return null;
        float spread = 0;
        for (int k = 0; k < Size; k++)
        {
            float x = _ar[k] * _br[k] + _ai[k] * _bi[k], y = _ai[k] * _br[k] - _ar[k] * _bi[k], power = _br[k] * _br[k] + _bi[k] * _bi[k];
            // Every frequency counts the same, except those in which there is hardly an echo.
            float counts = power / (power + 0.01f * mean);
            spread += counts;
            float weight = counts / (MathF.Sqrt(x * x + y * y) + 1e-12f);
            _ar[k] = x * weight;
            _ai[k] = y * weight;
        }
        // Single tones fit at many places.
        if (spread < Spread * Size) return null;
        _fft.Run(_ar, _ai, true);
        int best = 0;
        float sum = 0, near = 0;
        for (int i = 0; i < Size; i++) sum += _ar[i] * _ar[i];
        for (int lag = -Far; lag <= Far; lag++)
        {
            float v = At(lag);
            if (v > At(best)) best = lag;
            if (Math.Abs(lag) <= Near) near = MathF.Max(near, v);
        }
        if (At(best) < Sure * MathF.Sqrt(sum / Size)) { _other = 0; return null; }
        float a = At(best - 1), b = At(best), c = At(best + 1), bend = a - 2 * b + c;
        float found = best + (bend < 0 ? 0.5f * (a - c) / bend : 0);
        if (Math.Abs(best) <= Near) { _other = 0; return found; }
        // A single answer can be a repeating beat.
        if (b < Better * near) { _other = 0; return null; }
        // A chord also fits after one of its own periods, but never as well as at the right place.
        // Someone's voice hides that difference, but then the other places don't fit at all.
        float least = 1;
        for (int lag = -Near; lag <= Near; lag++) least = MathF.Min(least, Left(lag));
        if (Left(best) > (b < Clear * near ? Worth : 1.02f) * least) { _other = 0; return null; }
        float before = _other;
        _other = found;
        if (Math.Abs(found - before) > 2) return null;
        _other = 0;
        return found;
    }

    float At(int lag) => _ar[lag & (Size - 1)];

    /// <summary>Which part of the microphone's sound would be left if the echo came so many samples later than expected.</summary>
    float Left(int lag)
    {
        float together = 0, heard = 1e-9f, expected = 1e-9f;
        for (int i = Math.Max(0, lag); i < Size + Math.Min(0, lag); i++)
        {
            float m = _mic[i], e = _echo[i - lag];
            together += m * e;
            heard += m * m;
            expected += e * e;
        }
        return 1 - MathF.Max(0, together) * together / (heard * expected);
    }

    /// <summary>From now on the echo is expected so many samples later.</summary>
    public void Moved(float by)
    {
        for (int i = 0; i < Size; i++) _br[i] = _echo[i];
        for (int i = 0; i < Size; i++)
        {
            float at = i - by;
            int whole = (int)MathF.Floor(at);
            float part = at - whole;
            _echo[i] = whole < 0 || whole + 1 >= Size ? 0 : (1 - part) * _br[whole] + part * _br[whole + 1];
        }
    }
}

/// <summary>A plain radix-2 Fourier transform in place.</summary>
sealed class Fft
{
    readonly int _size;
    readonly float[] _c, _s;

    public Fft(int size)
    {
        _size = size;
        _c = new float[size / 2];
        _s = new float[size / 2];
        for (int i = 0; i < size / 2; i++) (_s[i], _c[i]) = ((float)Math.Sin(2 * Math.PI * i / size), (float)Math.Cos(2 * Math.PI * i / size));
    }

    public void Run(float[] re, float[] im, bool back)
    {
        for (int i = 1, j = 0; i < _size; i++)
        {
            int bit = _size >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j |= bit;
            if (i >= j) continue;
            (re[i], re[j]) = (re[j], re[i]);
            (im[i], im[j]) = (im[j], im[i]);
        }
        for (int half = 1; half < _size; half *= 2)
        {
            int stride = _size / (2 * half);
            for (int start = 0; start < _size; start += 2 * half)
                for (int k = 0; k < half; k++)
                {
                    float wr = _c[k * stride], wi = back ? _s[k * stride] : -_s[k * stride];
                    int a = start + k, b = a + half;
                    float tr = re[b] * wr - im[b] * wi, ti = re[b] * wi + im[b] * wr;
                    re[b] = re[a] - tr;
                    im[b] = im[a] - ti;
                    re[a] += tr;
                    im[a] += ti;
                }
        }
        if (!back) return;
        for (int i = 0; i < _size; i++)
        {
            re[i] /= _size;
            im[i] /= _size;
        }
    }
}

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
        _above = !expected && (!only || ratio > More * _usual) ? _above + 1 : 0;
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

/// <summary>
/// Brings the two sounds together, which arrive on different threads and with an unknown shift, and takes
/// one out of the other. 16 kHz mono. The same as MusicRemover in the phone app.
/// </summary>
sealed class EchoRemover(Action<string> log)
{
    /// <summary>Head: the filter begins this much before the echo, so that small changes don't matter.</summary>
    public const int Head = 512;
    const int Look = 8_000, Same = 300, Near = 24, LongestWait = 12_800, Loud = 100, Latest = 12_800, Settle = 24_000, Unsure = 10 * 16_000;

    readonly object _lock = new();
    readonly Ring _speaker = new(), _mic = new();
    readonly EchoDelay _delay = new();
    readonly Clocks _clocks = new();
    EchoTracker _tracker = new();
    EchoCanceller _canceller = new();
    readonly short[] _micPart = new short[EchoCanceller.Block], _speakerPart = new short[EchoCanceller.Block];
    readonly EchoGate _gate = new();
    long _offset, _done, _nextLook = Look, _loudUntil = long.MinValue, _foundAt, _held, _nextReport = 160_000;
    bool _began;
    int _moves;

    /// <summary>Tries another place for the echo at the same time, and takes over once it takes out clearly more.</summary>
    sealed class Rival(EchoCanceller canceller, double shift)
    {
        public readonly EchoCanceller Canceller = canceller;
        public readonly double Shift = shift;
        public double Left, Other;
        public int Blocks;
    }

    /// <summary>In blocks with sound: when a rival can win at the earliest, and when it is given up.</summary>
    const int Soonest = 16, Tries = 125;
    const double Clearer = 0.6;
    readonly short[] _nothing = new short[EchoCanceller.Block];
    Rival? _rival;
    double? _refused;
    long _refusedAt;

    // How well it works lately, to begin again if it doesn't at all.
    const int Patience = 190, MostPatience = 1_500;
    const double Useless = 0.7;
    int _failed, _tried, _patience = Patience;

    // In a pause nothing can be measured, so there the usual difference of the clocks counts, not the last guess.
    const int Pause = 12;
    double _steady;
    int _quiet;

    // After a pause, until the filter has proved that it still works.
    const int Long = 60, Early = 25, Far = 9_600;
    int _early;
    // The part of the time lately in which only a louder voice came through. More than that would lock the user out.
    const double Most = 0.2;
    double _strict;
    bool _knows;
    double _earlyHeard, _earlyLeft;
    readonly SoundFit _fit = new();
    readonly Arrival _micCame = new(), _speakerCame = new();
    double _before, _after, _samples, _cut;
    /// <summary>How much of the microphone's sound is louder than it can hear, which nothing can take out. 0 to 1.</summary>
    double Cut => _samples > 0 ? _cut / _samples : 0;
    double? _other;

    public bool Found { get; private set; }

    /// <summary>By how many dB the sound of the speakers got less in the last seconds.</summary>
    public double Less => _leftLong > 0 ? 10 * Math.Log10(_heardLong / _leftLong) : 0;
    double _heardLong, _leftLong;

    /// <summary>What the speakers play.</summary>
    public void Played(ReadOnlySpan<short> sound)
    {
        lock (_lock)
        {
            _speaker.Add(sound);
            _speakerCame.Add(sound.Length);
        }
    }

    /// <summary>What the microphone hears. Returns what is ready, always whole blocks.</summary>
    /// <param name="strict">Gets the same for Claude: rather silence than an echo that it could take for the user.</param>
    public short[] Heard(ReadOnlySpan<short> sound, List<short>? strict = null)
    {
        lock (_lock)
        {
            if (!_began && _speaker.End > 0)
            {
                _began = true;
                _offset = _speaker.End - _mic.End - sound.Length;
            }
            _mic.Add(sound);
            _micCame.Add(sound.Length);
            if (_began && _mic.End >= _nextLook) LookForShift();
            var ready = new List<short>();
            var clean = new short[EchoCanceller.Block];
            while (_mic.End - _done >= EchoCanceller.Block && Remove(clean))
            {
                ready.AddRange(clean);
                if (strict != null)
                {
                    Restrain(clean);
                    strict.AddRange(clean);
                }
                _done += EchoCanceller.Block;
            }
            return ready.ToArray();
        }
    }

    /// <summary>False to wait for the speakers' sound.</summary>
    bool Remove(short[] clean)
    {
        _mic.Copy(_done, _micPart);
        if (!Found)
        {
            _micPart.CopyTo(clean, 0);
            return true;
        }
        double from = _done + _offset - _clocks.Shift(_done) + Head;
        if (from + clean.Length + 3 > _speaker.End)
        {
            if (_mic.End - _done <= LongestWait) return false;
            _micPart.CopyTo(clean, 0);
            return true;
        }
        _speaker.Copy(from, 1 - _clocks.Rate, _speakerPart);
        _canceller.Process(_micPart, _speakerPart, clean);
        _fit.Add(_micPart, _speakerPart);
        if (_tracker.Hear(_micPart, _canceller.Expected) is float later) Track(later);
        Compete();
        Rest();
        for (int i = 0; i < clean.Length; i++)
        {
            _before += (double)_micPart[i] * _micPart[i];
            _samples++;
            if (Math.Abs((int)_micPart[i]) >= 32_000) _cut++;
            _after += (double)clean[i] * clean[i];
        }
        if (_canceller.Played > 1e-4f)
        {
            _heardLong += 0.004 * (_canceller.Left + _canceller.Removed - _heardLong);
            _leftLong += 0.004 * (_canceller.Left - _leftLong);
        }
        if (_done >= _nextReport)
        {
            if (_before > 0 && _after > 0)
                log(FormattableString.Invariant($"The speakers' sound is {10 * Math.Log10(_before / _after):F0} dB less, their clock {_clocks.Rate * 1e6:F0} millionths off, moved {_moves} times, microphone at {10 * Math.Log10(_before / Math.Max(1, _samples)):F0} dB, {Cut:P2} cut off; {Fit()}"));
            _before = _after = _samples = _cut = 0;
            _nextReport = Math.Min(_done * 2, _done + 2 * 960_000);
        }
        return true;
    }

    void Compete()
    {
        if (_rival is not Rival rival) return;
        double from = _done + _offset - rival.Shift - _clocks.Rate * (_done - _refusedAt) + Head;
        if (from + EchoCanceller.Block + 3 > _speaker.End) { _rival = null; return; }
        _speaker.Copy(from, 1 - _clocks.Rate, _speakerPart);
        rival.Canceller.Process(_micPart, _speakerPart, _nothing);
        if (rival.Canceller.Played < 1e-4f && _canceller.Played < 1e-4f) return;
        // Its first blocks are missing the echo of what came before.
        if (++rival.Blocks <= 12) return;
        rival.Left += rival.Canceller.Left;
        rival.Other += Math.Min(_canceller.Left, _canceller.Left + _canceller.Removed);
        if (rival.Blocks >= 12 + Soonest && rival.Left < Clearer * rival.Other)
        {
            _canceller = rival.Canceller;
            _clocks.Correct(_done, rival.Shift + _clocks.Rate * (_done - _refusedAt) - _clocks.Shift(_done), 0);
            _tracker = new EchoTracker();
            _rival = null;
            _refused = null;
            _failed = _tried = 0;
            Moved();
            _gate.Fits();
        }
        else if (rival.Blocks > Tries || rival.Blocks >= 12 + 2 * Soonest && rival.Left > rival.Other)
        {
            _rival = null;
            _refused = rival.Shift;
        }
    }

    void Rest()
    {
        if (_canceller.Played < 1e-5f)
        {
            if (++_quiet == Pause) _clocks.Set(_done, _steady);
            return;
        }
        if (_quiet > Long) { _early = 5 * Early; _earlyHeard = _earlyLeft = 0; }
        _quiet = 0;
        if (_canceller.Played < 1e-4f) return;
        if (_early > 0)
        {
            _early--;
            _earlyHeard += _canceller.Left + _canceller.Removed;
            _earlyLeft += _canceller.Left;
            if (_early % Early == 0)
            {
                if (_earlyLeft < 0.4 * _earlyHeard) _early = 0;
                _earlyHeard = _earlyLeft = 0;
            }
        }
        _steady += 0.001 * (_clocks.Rate - _steady);
        if (_canceller.Left > Useless * (_canceller.Left + _canceller.Removed)) _failed++;
        if (++_tried < _patience) return;
        // Not all of it, because the user's own words can't be taken out either.
        bool useless = _failed > 0.8 * _tried;
        _failed = _tried = 0;
        if (!useless) { _patience = Patience; return; }
        _patience = Math.Min(_patience * 2, MostPatience);
        // Music repeats itself, so the first place found can be a beat too early or too late.
        Found = false;
        _rival = null;
        _refused = _other = null;
        _delay.Reset();
        _nextLook = _mic.End;
    }

    void Track(float later)
    {
        bool jump = Math.Abs(later) > 8;
        double by = jump ? later : 0.4 * later;
        if (jump)
        {
            _canceller.Restore();
            Moved();
        }
        _clocks.Correct(_done + EchoCanceller.Block, by, jump ? 0 : 5e-5 * later);
        _tracker.Moved((float)by);
    }

    void Moved()
    {
        _moves++;
        _gate.Close();
    }

    /// <summary>What could have been taken out, and whether both sounds came steadily.</summary>
    public string Fit() => $"{_fit.Take() ?? "too little to compare"}; microphone {_micCame.Take()}, speakers {_speakerCame.Take()}";

    /// <summary>How loud the speakers were at most around the place where the echo should be, or only after it.</summary>
    float Around(bool after = false)
    {
        long middle = _done + _offset - (long)_clocks.Shift(_done);
        float most = 0;
        for (long at = middle - (after ? 0 : Far); at < Math.Min(middle + Far, _speaker.End - EchoCanceller.Block); at += EchoCanceller.Block)
        {
            _speaker.Copy(at, _nothing);
            float sum = 0;
            foreach (short x in _nothing) sum += x / 32768f * (x / 32768f);
            most = MathF.Max(most, sum);
        }
        return most;
    }

    void Restrain(short[] clean)
    {
        _gate.Unsure = _strict < Most && (_early > 0 || _rival is Rival now && now.Blocks > 12 && now.Left < now.Other);
        if (_canceller.Played > 1e-4f) _strict += 0.001 * ((_gate.Unsure ? 1 : 0) - _strict);
        if (!Found && _knows)
        {
            // Looks for the place again. It is known how loud the echo gets, so the user, who is louder, still comes through.
            float heard = 0;
            foreach (short x in clean) heard += x / 32768f * (x / 32768f);
            _gate.Unsure = true;
            _gate.Pass(clean, heard, 0, heard, Around());
            return;
        }
        if (Found)
        {
            float played = _canceller.Played;
            if (_quiet <= Long) { if (_gate.Unsure) played = MathF.Max(played, Around()); }
            else if (Around(true) is var soon and > 1e-4f)
            {
                // The speakers have begun again, but by the usual delay their echo isn't due yet. After a pause it can
                // come sooner, above all with Bluetooth, and then those first words would pass for the user's.
                _gate.Unsure = true;
                played = MathF.Max(played, soon);
            }
            _gate.Pass(clean, _canceller.Left + _canceller.Removed, _canceller.Echo, _canceller.Left, played);
        }
        // Until it is known how the echo sounds, silence while something plays and as long after it as an echo can take.
        _speaker.Copy(_done + _offset, _speakerPart);
        if (Array.Exists(_speakerPart, s => Math.Abs((int)s) > Loud)) _loudUntil = _done + Latest;
        _knows |= Found && _done > _foundAt + Settle;
        if (_done >= _loudUntil || Silent || _knows) return;
        Array.Clear(clean);
        if (Found || (_held += clean.Length) < Unsure) return;
        Silent = true;
        log("No echo found, as with headphones");
    }

    /// <summary>Nothing of the speakers' sound reaches the microphone, as with headphones.</summary>
    public bool Silent { get; set; }

    void LookForShift()
    {
        const int size = EchoDelay.Size / 2;
        // Often while the filter takes nothing out, so that the user can be told from the echo again soon.
        _nextLook = _mic.End + (!Found ? Look : _gate.Lost ? Look / 2 : Look * 2);
        // The newest part of which both are there.
        long first = Math.Min(_mic.End, _speaker.End - _offset) - size;
        if (first < 0) return;
        short[] mic = new short[size], speaker = new short[size];
        _mic.Copy(first, mic);
        _speaker.Copy(first + _offset, speaker);
        if (_delay.Find(mic, speaker) is not double found) return;
        if (Found) Follow(found, first + size / 2);
        else Begin(found);
    }

    void Begin(double found)
    {
        // A single answer can be a repeating beat.
        double? before = _other;
        _other = found;
        if (before == null || Math.Abs(found - before.Value) > Same) return;
        _other = null;
        Found = true;
        Silent = false;
        _foundAt = _mic.End;
        _clocks.Start(_mic.End, found);
        if (_knows) _early = 5 * Early;
        _rival = null;
        _refused = null;
        _canceller = new EchoCanceller();
        _tracker = new EchoTracker();
        log($"Echo found, {found / 16:F0} ms apart");
    }

    /// <summary>
    /// Looks all the time where the echo is, also while everything seems fine: the delay of a Bluetooth speaker
    /// can change while nothing plays, and by more than the tracker can see.
    /// </summary>
    void Follow(double found, long middle)
    {
        double? before = _other;
        _other = found;
        if (_rival != null || Math.Abs(found - _clocks.Shift(middle)) < Near) return;
        if (before == null || Math.Abs(found - before.Value) > Near) return;
        if (_refused is double no && Math.Abs(found - no) < Near && _done - _refusedAt < 160_000) return;
        // The room is still the same, so what the filter knows is right at the new place too.
        _refusedAt = _done;
        _rival = new Rival(_canceller.Twin(), found);
    }

    /// <summary>
    /// The microphone and the speakers can run on different clocks, which differ by some millionths, above all
    /// with Bluetooth. That moves the echo all the time, and a filter that has to follow that never becomes exact.
    /// </summary>
    sealed class Clocks
    {
        const double Fastest = 0.001;
        double _base;
        long _at;

        /// <summary>Samples that the shift grows by with every sample.</summary>
        public double Rate { get; private set; }

        public double Shift(long sample) => _base + Rate * (sample - _at);

        public void Correct(long sample, double by, double faster)
        {
            _base = Shift(sample) + by;
            _at = sample;
            Rate = Math.Clamp(Rate + faster, -Fastest, Fastest);
        }

        public void Set(long sample, double rate)
        {
            _base = Shift(sample);
            _at = sample;
            Rate = rate;
        }

        public void Start(long sample, double shift)
        {
            _base = shift;
            _at = sample;
            Rate = 0;
        }
    }

    /// <summary>The last seconds of a sound, by the number of the sample. Before and after them is silence.</summary>
    sealed class Ring
    {
        readonly short[] _data = new short[1 << 17];
        public long End { get; private set; }

        public void Add(ReadOnlySpan<short> sound)
        {
            for (int i = 0; i < sound.Length; i++) _data[(End + i) & (_data.Length - 1)] = sound[i];
            End += sound.Length;
        }

        short At(long at) => at < 0 || at >= End || at < End - _data.Length ? (short)0 : _data[at & (_data.Length - 1)];

        public void Copy(long from, short[] into)
        {
            for (int i = 0; i < into.Length; i++) into[i] = At(from + i);
        }

        /// <summary>Every <paramref name="step"/>th sample, also between two of them.</summary>
        public void Copy(double from, double step, short[] into)
        {
            for (int i = 0; i < into.Length; i++)
            {
                double exact = from + i * step;
                long at = (long)Math.Floor(exact);
                float t = (float)(exact - at), a = At(at - 1), b = At(at), c = At(at + 1), d = At(at + 2);
                // Hermite's cubic curve through the four around it.
                float y = b + 0.5f * t * (c - a + t * (2 * a - 5 * b + 4 * c - d + t * (3 * (b - c) + d - a)));
                into[i] = (short)Math.Clamp(y, -32768, 32767);
            }
        }
    }
}
