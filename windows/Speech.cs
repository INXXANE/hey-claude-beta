using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace HeyClaude;

/// <summary>
/// Hears whether the user is speaking, with the Silero voice detector. It listens next to Claude, on the
/// same microphone, but without what this laptop plays: a song must not pass for the user. Nothing is kept.
/// </summary>
sealed class Speech : IDisposable
{
    readonly SpeechDetector _detector;
    readonly MusicTap _music;
    /// <summary>Its own, only while this app doesn't listen for the phrase.</summary>
    Microphone? _microphone;
    long _spokeAt = long.MinValue / 2, _soundAt = Environment.TickCount64;

    /// <param name="quieter">Speech this many dB quieter than the phrase is a song or somebody further away.</param>
    public Speech(MusicTap music, float phrase, float quieter)
    {
        _detector = new SpeechDetector(phrase - quieter);
        _phrase = phrase;
        _music = music;
        _music.Clean += Hear;
        ChooseMicrophone();
    }

    readonly float _phrase;
    public float Quieter { set => _detector.Floor = _phrase - value; }

    void Hear(short[] chunk)
    {
        long now = Environment.TickCount64;
        Volatile.Write(ref _soundAt, now);
        if (_detector.Accept(chunk)) Volatile.Write(ref _spokeAt, now);
    }

    /// <summary>The user can turn listening for the phrase off and on in the middle of a conversation.</summary>
    void ChooseMicrophone()
    {
        if (_music.Running == (_microphone == null)) return;
        if (_microphone != null)
        {
            _microphone.Dispose();
            _microphone = null;
            return;
        }
        _microphone = new Microphone(Hear, _ => { });
        _microphone.Start();
    }

    /// <summary>Without any sound from the microphone the user may be speaking, so assume that for a while.</summary>
    public bool Speaking(long now)
    {
        ChooseMicrophone();
        return now - Volatile.Read(ref _spokeAt) < 200 || now - Volatile.Read(ref _soundAt) is > 3_000 and < 3_200;
    }

    public string Describe() => _detector.Describe();

    public void Dispose()
    {
        _music.Clean -= Hear;
        _microphone?.Dispose();
        _detector.Dispose();
    }
}

/// <summary>Finds speech in 16 kHz sound, however quiet the microphone is.</summary>
sealed class SpeechDetector : IDisposable
{
    const int Window = 512, Context = 64, Enough = 3;

    readonly InferenceSession _model;
    readonly float[] _input = new float[Context + Window];
    volatile float _floor;
    public float Floor { set => _floor = value; }
    readonly Queue<bool> _recent = new();
    readonly object _lock = new();
    DenseTensor<float> _state = new(new[] { 2, 1, 128 });
    int _filled;
    float _loudest, _surest;
    bool _closed;

    /// <param name="floor">In dB. What is quieter doesn't count.</param>
    public SpeechDetector(float floor)
    {
        _floor = floor;
        using var options = new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1 };
        _model = new InferenceSession(Model.ReadResource("silero_vad.onnx"), options);
    }

    /// <summary>True if there was speech in the last quarter of a second.</summary>
    public bool Accept(short[] sound)
    {
        lock (_lock)
        {
            if (_closed) return false;
            foreach (short s in sound)
            {
                _input[Context + _filled++] = s / 32768f;
                if (_filled < Window) continue;
                _filled = 0;
                Hear();
            }
            return _recent.Count(x => x) >= Enough;
        }
    }

    void Hear()
    {
        double sum = 0;
        for (int i = Context; i < _input.Length; i++) sum += (double)_input[i] * _input[i];
        float level = 20 * MathF.Log10(MathF.Max(MathF.Sqrt((float)(sum / Window)) * 32768, 1));
        using var result = _model.Run(new[]
        {
            NamedOnnxValue.CreateFromTensor("input", new DenseTensor<float>(_input, new[] { 1, _input.Length })),
            NamedOnnxValue.CreateFromTensor("state", _state),
            NamedOnnxValue.CreateFromTensor("sr", new DenseTensor<long>(new[] { 16000L }, ReadOnlySpan<int>.Empty)),
        });
        float sure = result.First(r => r.Name == "output").AsEnumerable<float>().First();
        _state = result.First(r => r.Name == "stateN").AsTensor<float>().ToDenseTensor();
        Array.Copy(_input, Window, _input, 0, Context);
        _recent.Enqueue(sure > 0.5f && level > _floor);
        while (_recent.Count > 8) _recent.Dequeue();
        _loudest = MathF.Max(level, _loudest * 0.98f);
        _surest = MathF.Max(sure, _surest * 0.98f);
    }

    /// <summary>For the log: the last seconds, without anything that was said.</summary>
    public string Describe()
    {
        lock (_lock) return FormattableString.Invariant($"{_loudest:F0} dB of {_floor:F0}, speech {_surest:F2}");
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _closed = true;
            _model.Dispose();
        }
    }
}
