using System;

namespace HeyClaude;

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
