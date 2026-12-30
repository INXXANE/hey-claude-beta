using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace HeyClaude;

/// <summary>One small ONNX model with a single float input and output.</summary>
sealed class Model : IDisposable
{
    readonly InferenceSession _session;
    readonly string _input;

    public Model(string name, string sha256)
    {
        byte[] bytes = ReadResource(name);
        if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(name + " is damaged");
        using var options = new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1 };
        _session = new InferenceSession(bytes, options);
        _input = _session.InputMetadata.Keys.First();
    }

    public int[] InputShape => _session.InputMetadata[_input].Dimensions;

    public float[] Run(float[] input, params int[] shape)
    {
        var tensor = new DenseTensor<float>(input, shape);
        using var result = _session.Run(new[] { NamedOnnxValue.CreateFromTensor(_input, tensor) });
        return result.First().AsEnumerable<float>().ToArray();
    }

    public void Dispose() => _session.Dispose();

    public static byte[] ReadResource(string name)
    {
        using Stream s = typeof(Model).Assembly.GetManifestResourceStream(name)
            ?? throw new FileNotFoundException(name);
        using var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }
}

/// <summary>
/// openWakeWord front end: every 80 ms of 16 kHz sound becomes one 96-number speech embedding.
/// Mirrors FeatureExtractor.kt in the phone app.
/// </summary>
sealed class FeatureExtractor : IDisposable
{
    public const int Chunk = 1280, Bins = 32, Window = 76, Size = 96;
    const int Context = 480, MaxFeatures = 32;

    readonly Model _mel = new("melspectrogram.onnx", "ba2b0e0f8b7b875369a2c89cb13360ff53bac436f2895cced9f479fa65eb176f");
    readonly Model _embedding = new("embedding_model.onnx", "70d164290c1d095d1d4ee149bc5e00543250a7316b59f31d056cff7bd3075c1f");
    readonly float[] _mels = new float[Window * Bins];
    readonly List<float[]> _features = new();
    float[] _history = Array.Empty<float>();

    public FeatureExtractor() => Reset();

    public void Reset()
    {
        _history = Array.Empty<float>();
        Array.Fill(_mels, 1f);
        _features.Clear();
    }

    public void Accept(short[] chunk)
    {
        var input = new float[_history.Length + Chunk];
        _history.CopyTo(input, 0);
        for (int i = 0; i < Chunk; i++) input[_history.Length + i] = chunk[i];
        _history = input[^Context..];

        float[] mel = _mel.Run(input, 1, input.Length);
        for (int i = 0; i < mel.Length; i++) mel[i] = mel[i] / 10f + 2f;
        int n = Math.Min(mel.Length, _mels.Length);
        Array.Copy(_mels, n, _mels, 0, _mels.Length - n);
        Array.Copy(mel, mel.Length - n, _mels, _mels.Length - n, n);

        _features.Add(_embedding.Run((float[])_mels.Clone(), 1, Window, Bins, 1));
        if (_features.Count > MaxFeatures) _features.RemoveAt(0);
    }

    /// <summary>The last embeddings, oldest first, joined together; null until there are enough.</summary>
    public float[]? Latest(int count)
    {
        if (_features.Count < count) return null;
        var flat = new float[count * Size];
        for (int i = 0; i < count; i++) _features[_features.Count - count + i].CopyTo(flat, i * Size);
        return flat;
    }

    public void Dispose()
    {
        _mel.Dispose();
        _embedding.Dispose();
    }
}

/// <summary>Compares live sound with the user's own recordings of the phrase.</summary>
sealed class VoiceMatcher
{
    public const int Frames = 16, VectorSize = Frames * FeatureExtractor.Size;
    const int BestOf = 3;
    static readonly float[][] Stats = System.Text.Encoding.UTF8.GetString(Model.ReadResource("voice_stats.txt"))
        .Trim().Split('\n')
        .Select(l => l.Trim().Split(' ').Select(v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray())
        .ToArray();

    readonly IReadOnlyList<float[]> _templates;
    public VoiceMatcher(IReadOnlyList<float[]> templates) => _templates = templates;

    /// <summary>Removes what all speech has in common and scales to length one.</summary>
    public static float[] ToVector(float[] window)
    {
        var v = new float[window.Length];
        double sum = 0;
        for (int i = 0; i < v.Length; i++)
        {
            int k = i % FeatureExtractor.Size;
            v[i] = (window[i] - Stats[0][k]) / Stats[1][k];
            sum += (double)v[i] * v[i];
        }
        float length = (float)Math.Sqrt(sum);
        if (length > 0) for (int i = 0; i < v.Length; i++) v[i] /= length;
        return v;
    }

    public float Score(float[] window)
    {
        float[] live = ToVector(window);
        float score = _templates
            .Select(t => { float dot = 0; for (int i = 0; i < live.Length; i++) dot += live[i] * t[i]; return dot; })
            .OrderByDescending(x => x).Take(BestOf).Average();
        return Math.Clamp(score, 0f, 1f);
    }
}

sealed class Detector : IDisposable
{
    const int Patience = 2;
    readonly Model _phrase = new("hey_claude.onnx", "3b37e6def0e31c302520da8434c5720c7da6409874dfe721edf0acd0b0125f7f");
    readonly int _frames;
    int _streak;
    /// <summary>For "Claude" after a pause, and with "Hey", "Yo" or "Okay" before it. Made with computer voices.</summary>
    readonly Model _names = new("claude_names.onnx", "18cdcc2d6f1d3e018a0f0bf506ebf0b77c9a0c110c551dc556d845af8cfeb2f8");
    int _nameStreak, _greetStreak;
    const int NameFrames = 16;

    public FeatureExtractor Features { get; } = new();
    public VoiceMatcher? Voice { get; set; }
    public volatile float Threshold = 0.25f, VoiceThreshold = 0.65f;
    public float Score { get; private set; }
    public float VoiceScore { get; private set; }

    /// <summary>"Claude" alone has to be heard more clearly, because it is short and like other words.</summary>
    public const float NameThreshold = 0.5f, GreetThreshold = 0.9f;
    public float NameScore { get; private set; }
    public float GreetScore { get; private set; }
    /// <summary>In the last piece somebody said "Claude", alone or with a greeting.</summary>
    public bool Name { get; private set; }

    public Detector() => _frames = _phrase.InputShape[1];

    public void Reset()
    {
        Features.Reset();
        _streak = _nameStreak = _greetStreak = 0;
        Score = VoiceScore = NameScore = GreetScore = 0;
        Name = false;
    }

    public bool Process(short[] chunk)
    {
        Features.Accept(chunk);
        float[]? window = Features.Latest(_frames);
        Score = window == null ? 0 : _phrase.Run(window, 1, _frames, FeatureExtractor.Size)[0];
        _streak = Score >= Threshold ? _streak + 1 : 0;

        float[]? last = Features.Latest(NameFrames);
        float[] names = last == null ? new float[2] : _names.Run(last, 1, NameFrames, FeatureExtractor.Size);
        (NameScore, GreetScore) = (names[0], names[1]);
        _nameStreak = NameScore + GreetScore >= NameThreshold ? _nameStreak + 1 : 0;
        _greetStreak = GreetScore >= GreetThreshold ? _greetStreak + 1 : 0;
        Name = _nameStreak >= Patience || _greetStreak >= Patience;

        float[]? voice = Voice == null ? null : Features.Latest(VoiceMatcher.Frames);
        VoiceScore = voice == null ? 0 : Voice!.Score(voice);

        // The trained voice is a second way to trigger, so it can only catch more.
        if (_streak < Patience && !(voice != null && VoiceScore >= VoiceThreshold)) return false;
        _streak = 0;
        return true;
    }

    public void Dispose()
    {
        _phrase.Dispose();
        _names.Dispose();
        Features.Dispose();
    }
}

/// <summary>Finds each repeat of the phrase in a training session. Only numbers are kept, no sound.</summary>
sealed class Enroller
{
    public enum Result { None, Accepted, Rejected }
    const int Warmup = 10, Quiet = 5, MinSpeech = 4, MaxSpeech = 18, Stuck = 40;
    const float LoudFactor = 3, MinLoud = 100, MaxFloor = 600;

    readonly FeatureExtractor _features;
    int _chunks, _first = -1, _last, _quiet;
    float _floor;

    public List<float[]> Templates { get; } = new();
    public Enroller(FeatureExtractor features) => _features = features;

    public Result Accept(short[] chunk)
    {
        _features.Accept(chunk);
        float level = Level(chunk);
        int index = _chunks++;
        if (index < Warmup)
        {
            _floor = Math.Max(_floor, Math.Min(level, MaxFloor));
            return Result.None;
        }
        if (level > Math.Max(LoudFactor * _floor, MinLoud))
        {
            if (_first < 0) _first = index;
            _last = index;
            _quiet = 0;
            if (index - _first <= Stuck) return Result.None;
            _floor = Math.Min(level, MaxFloor);
            _first = -1;
            return Result.Rejected;
        }
        if (_first < 0)
        {
            _floor = 0.95f * _floor + 0.05f * level;
            return Result.None;
        }
        if (++_quiet < Quiet) return Result.None;
        int length = _last - _first + 1;
        _first = -1;
        float[]? window = _features.Latest(VoiceMatcher.Frames);
        if (length < MinSpeech || length > MaxSpeech || window == null) return Result.Rejected;
        Templates.Add(VoiceMatcher.ToVector(window));
        return Result.Accepted;
    }

    public static float Level(short[] chunk)
    {
        double sum = 0;
        foreach (short s in chunk) sum += (double)s * s;
        return (float)Math.Sqrt(sum / chunk.Length);
    }
}
