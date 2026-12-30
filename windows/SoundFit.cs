using System;

namespace HeyClaude;

/// <summary>
/// Measures how much of the speakers' sound any filter could take out of the microphone's, for the log: numbers, no
/// sound. If that is little over some seconds and over a moment, something changes the sound on its way, such as the
/// laptop's own processing. If it is little only over some seconds, or only for high sounds, the delay isn't steady.
/// </summary>
sealed class SoundFit
{
    const int Size = 4_096, Step = Size / 2, Bins = Size / 2, Frames = 30, Long = 4;
    static readonly int[] Edges = { 25, 128, 512, Bins }; // 100, 500 and 2,000 Hz

    /// <summary>The powers of both and what they have in common, for every frequency.</summary>
    sealed class Sums
    {
        public readonly double[] Mic = new double[Bins], Speaker = new double[Bins], Re = new double[Bins], Im = new double[Bins];
        public int Count;

        public void Clear()
        {
            foreach (double[] a in new[] { Mic, Speaker, Re, Im }) Array.Clear(a);
            Count = 0;
        }

        /// <summary>In dB, for low, middle and high sounds.</summary>
        public double[] Best()
        {
            var best = new double[Edges.Length - 1];
            // By chance a few frames always have something in common.
            double chance = 1 / (0.9 * Math.Max(2, Count));
            for (int band = 0; band < best.Length; band++)
            {
                double all = 1e-12, rest = 1e-12;
                for (int k = Edges[band]; k < Edges[band + 1]; k++)
                {
                    double common = (Re[k] * Re[k] + Im[k] * Im[k]) / (Mic[k] * Speaker[k] + 1e-20);
                    all += Mic[k];
                    rest += Mic[k] * (1 - Math.Clamp((common - chance) / (1 - chance), 0, 0.9999));
                }
                best[band] = 10 * Math.Log10(all / rest);
            }
            return best;
        }
    }

    readonly Fft _fft = new(Size);
    readonly float[] _mic = new float[Size], _speaker = new float[Size], _window = new float[Size];
    readonly float[] _ar = new float[Size], _ai = new float[Size], _br = new float[Size], _bi = new float[Size];
    readonly Sums _short = new(), _long = new();
    double[]? _best, _bestLong;
    /// <summary>The filter gets the speakers' sound a little early, so that the echo can also come sooner. Here that would only count against it.</summary>
    readonly short[] _early = new short[EchoRemover.Head];
    int _filled, _parts, _at;

    public SoundFit()
    {
        for (int i = 0; i < Size; i++) _window[i] = 0.5f - 0.5f * MathF.Cos(2 * MathF.PI * i / Size);
    }

    /// <summary>What belongs together.</summary>
    public void Add(ReadOnlySpan<short> mic, ReadOnlySpan<short> speaker)
    {
        for (int i = 0; i < mic.Length; i++)
        {
            _mic[_filled] = mic[i] / 32768f;
            _speaker[_filled++] = _early[_at] / 32768f;
            _early[_at] = speaker[i];
            _at = (_at + 1) % _early.Length;
            if (_filled == Size) Measure();
        }
    }

    void Measure()
    {
        double played = 0;
        for (int i = 0; i < Size; i++)
        {
            _ar[i] = _mic[i] * _window[i];
            _br[i] = _speaker[i] * _window[i];
            played += _speaker[i] * _speaker[i];
        }
        Array.Copy(_mic, Step, _mic, 0, Size - Step);
        Array.Copy(_speaker, Step, _speaker, 0, Size - Step);
        _filled = Size - Step;
        // Between two songs there is nothing to compare.
        if (played / Size < 1e-6) return;
        Array.Clear(_ai);
        Array.Clear(_bi);
        _fft.Run(_ar, _ai, false);
        _fft.Run(_br, _bi, false);
        foreach (Sums s in new[] { _short, _long })
        {
            for (int k = 0; k < Bins; k++)
            {
                s.Mic[k] += _ar[k] * _ar[k] + _ai[k] * _ai[k];
                s.Speaker[k] += _br[k] * _br[k] + _bi[k] * _bi[k];
                s.Re[k] += _ar[k] * _br[k] + _ai[k] * _bi[k];
                s.Im[k] += _ai[k] * _br[k] - _ar[k] * _bi[k];
            }
            s.Count++;
        }
        if (_short.Count < Frames) return;
        // The best part is the one in which the user said nothing.
        Keep(ref _best, _short.Best());
        _short.Clear();
        if (++_parts < Long) return;
        _parts = 0;
        Keep(ref _bestLong, _long.Best());
        _long.Clear();
    }

    static void Keep(ref double[]? best, double[] now)
    {
        if (best == null) best = now;
        else for (int i = 0; i < now.Length; i++) best[i] = Math.Max(best[i], now[i]);
    }

    /// <summary>The best since the last call, or null if there was too little sound.</summary>
    public string? Take()
    {
        if (_best == null) return null;
        static string Text(double[] b) => FormattableString.Invariant($"{b[0]:F0}/{b[1]:F0}/{b[2]:F0}");
        string text = $"possible {Text(_best)} dB in 4 s" + (_bestLong == null ? "" : $", {Text(_bestLong)} dB in 15 s");
        _best = _bestLong = null;
        return text;
    }
}

/// <summary>Whether a sound device gives as many samples as the time that passes, for the log.</summary>
sealed class Arrival
{
    long _began, _samples;
    double _least, _most, _first;

    public void Add(int samples)
    {
        long now = Environment.TickCount64;
        if (_began == 0) _began = now;
        _samples += samples;
        // How many ms the sound is ahead of the clock.
        double ahead = _samples / 16.0 - (now - _began);
        if (_samples == samples) _least = _most = _first = ahead;
        _least = Math.Min(_least, ahead);
        _most = Math.Max(_most, ahead);
        _last = ahead;
    }

    double _last;

    public string Take()
    {
        string text = FormattableString.Invariant($"{_last - _first:+0;-0;0} ms ({_most - _least:F0} around)");
        _least = _most = _first = _last;
        return text;
    }
}
