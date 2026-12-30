using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace HeyClaude;

/// <summary>
/// Reads a few seconds of English speech on this laptop, with the Moonshine tiny model by Useful Sensors. Only to tell
/// whether somebody talks to Claude or about it. Neither the sound nor the words are kept.
/// </summary>
sealed class Recognizer : IDisposable
{
    const int Start = 1, End = 2;
    readonly InferenceSession _hear, _encode, _decode;
    readonly string[] _tokens;

    public Recognizer()
    {
        using var options = new SessionOptions { IntraOpNumThreads = 2, InterOpNumThreads = 1 };
        InferenceSession Open(string name) => new(Model.ReadResource(name), options);
        (_hear, _encode, _decode) = (Open("words_hear.onnx"), Open("words_encode.onnx"), Open("words_decode.onnx"));
        // Every line is a piece of a word and its number.
        _tokens = Encoding.UTF8.GetString(Model.ReadResource("words_tokens.txt")).Split('\n').Select(l => l.Split('\t', ' ')[0]).ToArray();
    }

    /// <summary>16 kHz mono. Nothing below half a second.</summary>
    public string Read(short[] sound)
    {
        if (sound.Length < 8_000) return "";
        float loudest = Math.Max(500, sound.Max(s => Math.Abs((int)s)));
        var input = new DenseTensor<float>(sound.Select(s => s / loudest * 0.7f).ToArray(), new[] { 1, sound.Length });
        using var heard = Run(_hear, input);
        DenseTensor<float> features = heard.First().AsTensor<float>().ToDenseTensor();
        using var encoded = Run(_encode, features, new DenseTensor<int>(new[] { features.Dimensions[1] }, new[] { 1 }));
        DenseTensor<float> context = encoded.First().AsTensor<float>().ToDenseTensor();
        var words = new List<int> { Start };
        // As fast as anybody can speak, so that it can't go on forever.
        int most = 4 + sound.Length * 6 / 16_000;
        while (words.Count <= most)
        {
            using var next = Run(_decode, new DenseTensor<int>(words.ToArray(), new[] { 1, words.Count }), context, new DenseTensor<int>(new[] { words.Count }, new[] { 1 }));
            ReadOnlySpan<float> all = next.First().AsTensor<float>().ToDenseTensor().Buffer.Span;
            all = all[^_vocabulary..];
            int best = 0;
            for (int i = 1; i < all.Length; i++) if (all[i] > all[best]) best = i;
            if (best == End) break;
            words.Add(best);
        }
        return string.Concat(words.Skip(1).Select(w => _tokens[w])).Replace('▁', ' ').Trim();
    }

    const int _vocabulary = 32_768;

    static IDisposableReadOnlyCollection<DisposableNamedOnnxValue> Run(InferenceSession model, params object[] inputs) =>
        model.Run(model.InputMetadata.Keys.OrderBy(k => k, StringComparer.Ordinal).Zip(inputs, (name, value) =>
            value is DenseTensor<float> f ? NamedOnnxValue.CreateFromTensor(name, f) : NamedOnnxValue.CreateFromTensor(name, (DenseTensor<int>)value)).ToList());

    public void Dispose()
    {
        _hear.Dispose();
        _encode.Dispose();
        _decode.Dispose();
    }
}
