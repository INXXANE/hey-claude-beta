using System;

namespace HeyClaude;

/// <summary>
/// Hears the user next to an echo that no filter takes out, because the speakers are loud, distort or have just
/// moved. For every pitch it knows how loud the echo gets at most, compared to what is played there. Claude's voice
/// leaves some pitches free at every moment, and there even a voice that is quieter than the echo stands out.
/// </summary>
sealed class EchoBands
{
    const int Size = 2 * EchoCanceller.Block, Kept = 256;
    /// <summary>Between these, 125 Hz to 5 kHz, each about as wide as the ear hears it.</summary>
    static readonly int[] Edges = { 4, 6, 8, 11, 15, 20, 26, 33, 42, 53, 66, 82, 102, 126, 160 };
    const int Bands = 14;
    /// <summary>In dB: how much louder than the echo at its loudest a pitch must be, and than the quiet room.</summary>
    const float Louder = 6, AboveRoom = 12;
    /// <summary>So many pitches at once, for so many blocks, are a voice.</summary>
    const int Enough = 3, Lasting = 3, Learning = 300;
    const float Up = 0.2f, Down = 0.002f, WithUser = 0.002f;

    readonly Fft _fft = new(Size);
    readonly float[] _re = new float[Size], _im = new float[Size], _speaker = new float[Size], _mic = new float[Size];
    readonly float[,] _played = new float[Kept, Bands];
    readonly float[] _now = new float[Bands], _most = new float[Bands], _reach = new float[Bands], _room = new float[Bands];
    long _blocks;
    int _long, _learned;

    public EchoBands()
    {
        Array.Fill(_reach, float.NaN);
        Array.Fill(_room, 60);
    }

    void Levels(float[] kept, ReadOnlySpan<short> sound)
    {
        Array.Copy(kept, Size / 2, kept, 0, Size / 2);
        for (int i = 0; i < Size / 2; i++) kept[Size / 2 + i] = sound[i];
        for (int i = 0; i < Size; i++) _re[i] = kept[i] * (0.5f - 0.5f * MathF.Cos(2 * MathF.PI * i / Size));
        Array.Clear(_im);
        _fft.Run(_re, _im, false);
        for (int b = 0; b < Bands; b++)
        {
            float sum = 0;
            for (int k = Edges[b]; k < Edges[b + 1]; k++) sum += _re[k] * _re[k] + _im[k] * _im[k];
            _now[b] = 10 * MathF.Log10(sum / Size + 1);
        }
    }

    /// <summary>The next block of what the speakers play.</summary>
    public void Played(ReadOnlySpan<short> sound)
    {
        Levels(_speaker, sound);
        for (int b = 0; b < Bands; b++) _played[_blocks % Kept, b] = _now[b];
        _blocks++;
    }

    /// <summary>Whether somebody speaks in the room.</summary>
    /// <param name="mic">What the microphone hears.</param>
    /// <param name="first">The number of the first block that can still be heard now, and of the last.</param>
    /// <param name="usual">The one that is heard now if nothing has moved.</param>
    public bool Voice(ReadOnlySpan<short> mic, long first, long usual, long last)
    {
        first = Math.Max(first, Math.Max(0, _blocks - Kept));
        last = Math.Min(last, _blocks - 1);
        float loudest = 0;
        for (int b = 0; b < Bands; b++)
        {
            float most = 0;
            for (long at = first; at <= last; at++)
                // The room goes on sounding for a while. Not counted from the last one: how far ahead it looks differs.
                most = MathF.Max(most, _played[at % Kept, b] - 0.8f * Math.Max(0, usual - 2 - at));
            _most[b] = most;
            loudest = MathF.Max(loudest, most);
        }
        bool plays = loudest > 20;
        if (plays && _learned < Learning) _learned++;
        _long = Count(mic, plays) >= Enough ? _long + 1 : 0;
        // Without knowing the echo there is nothing to compare with.
        return _learned >= Learning && _long >= Lasting;
    }

    int Count(ReadOnlySpan<short> mic, bool plays)
    {
        Levels(_mic, mic);
        int found = 0;
        for (int b = 0; b < Bands; b++)
        {
            if (!plays)
            {
                _room[b] += (_now[b] < _room[b] ? 0.1f : 0.002f) * (_now[b] - _room[b]);
                continue;
            }
            float ratio = _now[b] - MathF.Max(_most[b], 10);
            if (float.IsNaN(_reach[b])) _reach[b] = ratio;
            bool more = ratio > _reach[b] + Louder && _now[b] > _room[b] + AboveRoom;
            if (more) found++;
            _reach[b] += (more ? WithUser : ratio > _reach[b] ? Up : Down) * (ratio - _reach[b]);
        }
        return found;
    }
}
