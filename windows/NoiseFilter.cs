using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace HeyClaude;

/// <summary>
/// Makes the noise of the room, such as a fan or typing, much quieter before Claude hears it, with the small GTCRN
/// model by Xiaobin Rong. The model takes music for noise too. So some of everything stays, and what a phone in the
/// room plays can still be heard. 16 kHz mono.
/// </summary>
sealed class NoiseFilter : IDisposable
{
    /// <summary>Comes out this many samples later.</summary>
    public const int Delay = Size - Step;
    const int Size = 512, Step = 256, Bins = Size / 2 + 1;
    /// <summary>The part of the unfiltered sound that stays: noise gets at most 12 dB quieter.</summary>
    const float Stays = 0.25f;

    static readonly float[] Window = Enumerable.Range(0, Size).Select(i => MathF.Sin(MathF.PI * i / Size)).ToArray();

    readonly InferenceSession _model;
    readonly Fft _fft = new(Size);
    readonly float[] _in = new float[Size], _out = new float[Size], _re = new float[Size], _im = new float[Size];
    readonly DenseTensor<float> _mix = new(new[] { 1, Bins, 1, 2 });
    readonly Dictionary<string, DenseTensor<float>> _memory = new();
    int _filled = Size - Step;
    volatile bool _broken;

    public NoiseFilter()
    {
        using var options = new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1 };
        _model = new InferenceSession(Model.ReadResource("gtcrn.onnx"), options);
        foreach (var (name, about) in _model.InputMetadata)
            if (name != "mix") _memory[name] = new DenseTensor<float>(about.Dimensions);
    }

    /// <summary>Returns what is ready, always whole steps. If the model fails, the sound goes through as it is.</summary>
    public short[] Clean(short[] sound)
    {
        if (_broken) return sound;
        var ready = new List<short>(sound.Length + Step);
        try
        {
            foreach (short s in sound)
            {
                _in[_filled++] = s / 32768f;
                if (_filled < Size) continue;
                Filter();
                for (int i = 0; i < Step; i++) ready.Add((short)Math.Clamp(_out[i] * 32768, -32768, 32767));
                Array.Copy(_in, Step, _in, 0, Size - Step);
                Array.Copy(_out, Step, _out, 0, Size - Step);
                Array.Clear(_out, Size - Step, Step);
                _filled = Size - Step;
            }
        }
        catch (OnnxRuntimeException e)
        {
            // Rather with noise than not at all.
            _broken = true;
            Store.Log("Noise filter: " + e.Message);
            return sound;
        }
        return ready.ToArray();
    }

    void Filter()
    {
        for (int i = 0; i < Size; i++) _re[i] = _in[i] * Window[i];
        Array.Clear(_im);
        _fft.Run(_re, _im, false);
        for (int k = 0; k < Bins; k++) (_mix[0, k, 0, 0], _mix[0, k, 0, 1]) = (_re[k], _im[k]);

        var inputs = new List<NamedOnnxValue> { NamedOnnxValue.CreateFromTensor("mix", _mix) };
        inputs.AddRange(_memory.Select(m => NamedOnnxValue.CreateFromTensor(m.Key, m.Value)));
        using var result = _model.Run(inputs);
        Tensor<float> clean = result.First(r => r.Name == "enh").AsTensor<float>();
        foreach (string name in _memory.Keys.ToArray())
            _memory[name] = result.First(r => r.Name == name + "_out").AsTensor<float>().ToDenseTensor();

        for (int k = 0; k < Bins; k++)
        {
            _re[k] = Stays * _re[k] + (1 - Stays) * clean[0, k, 0, 0];
            _im[k] = Stays * _im[k] + (1 - Stays) * clean[0, k, 0, 1];
            if (k is > 0 and < Size / 2) (_re[Size - k], _im[Size - k]) = (_re[k], -_im[k]);
        }
        _fft.Run(_re, _im, true);
        for (int i = 0; i < Size; i++) _out[i] += _re[i] * Window[i];
    }

    public void Dispose() => _model.Dispose();
}
