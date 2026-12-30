using System;

namespace HeyClaude;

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
