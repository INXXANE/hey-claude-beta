using System;
using System.Linq;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace HeyClaude;

/// <summary>
/// Turns a second or more of speech into numbers that are alike for the same person and different for others, with
/// the CAM++ model by 3D-Speaker. The sound can't be made from them again.
/// </summary>
sealed class SpeakerModel : IDisposable
{
    const int Frame = 400, Step = 160, Size = 512, Bands = 80;
    static readonly float[] Window = Enumerable.Range(0, Frame).Select(i => MathF.Pow(0.5f - 0.5f * MathF.Cos(2 * MathF.PI * i / (Frame - 1)), 0.85f)).ToArray();
    static readonly float[][] Filters = MakeFilters();

    readonly InferenceSession _model;
    readonly string _input;
    readonly Fft _fft = new(Size);
    readonly float[] _re = new float[Size], _im = new float[Size];

    public SpeakerModel()
    {
        using var options = new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1 };
        _model = new InferenceSession(Model.ReadResource("speaker.onnx"), options);
        _input = _model.InputMetadata.Keys.First();
    }

    static float[][] MakeFilters()
    {
        static double Mel(double hz) => 1127 * Math.Log(1 + hz / 700);
        double low = Mel(20), step = (Mel(8_000) - low) / (Bands + 1);
        return Enumerable.Range(0, Bands).Select(b => Enumerable.Range(0, Size / 2).Select(k =>
        {
            double at = (Mel(k * 16_000.0 / Size) - low) / step - b;
            return (float)Math.Max(0, Math.Min(at, 2 - at));
        }).ToArray()).ToArray();
    }

    /// <summary>Of length one, so the product of two says how alike they are, up to 1.</summary>
    public float[] Describe(ReadOnlySpan<short> sound)
    {
        int frames = (sound.Length - Frame) / Step + 1;
        if (frames < 20) throw new ArgumentException("too short");
        var input = new DenseTensor<float>(new[] { 1, frames, Bands });
        for (int f = 0; f < frames; f++)
        {
            ReadOnlySpan<short> part = sound.Slice(f * Step, Frame);
            float mean = 0;
            foreach (short s in part) mean += s;
            mean /= Frame;
            for (int i = 0; i < Frame; i++) _re[i] = (part[i] - mean - 0.97f * (part[Math.Max(0, i - 1)] - mean)) * Window[i];
            Array.Clear(_re, Frame, Size - Frame);
            Array.Clear(_im);
            _fft.Run(_re, _im, false);
            for (int k = 0; k < Size / 2; k++) _re[k] = _re[k] * _re[k] + _im[k] * _im[k];
            for (int b = 0; b < Bands; b++)
            {
                float sum = 0;
                for (int k = 0; k < Size / 2; k++) sum += Filters[b][k] * _re[k];
                input[0, f, b] = MathF.Log(MathF.Max(sum, 1.19e-7f));
            }
        }
        for (int b = 0; b < Bands; b++)
        {
            float mean = 0;
            for (int f = 0; f < frames; f++) mean += input[0, f, b] / frames;
            for (int f = 0; f < frames; f++) input[0, f, b] -= mean;
        }
        using var result = _model.Run(new[] { NamedOnnxValue.CreateFromTensor(_input, input) });
        return Unit(result.First().AsEnumerable<float>().ToArray());
    }

    public static float[] Unit(float[] v)
    {
        float length = MathF.Sqrt(v.Sum(x => x * x)) + 1e-9f;
        return v.Select(x => x / length).ToArray();
    }

    public static float Alike(float[] a, float[] b)
    {
        float sum = 0;
        for (int i = 0; i < a.Length; i++) sum += a[i] * b[i];
        return sum;
    }

    public void Dispose() => _model.Dispose();
}
