using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace HeyClaude;

/// <summary>
/// What the speakers play, 16 kHz mono. While the laptop is busy some of it can get lost. Then the echo suddenly seems
/// to come later, and until it is found again Claude would hear itself. So this keeps a second in reserve, and puts
/// silence of the right length where something is missing, by the time at which Windows says each piece was played.
/// </summary>
sealed class Loopback : IDisposable
{
    const int Rate = 16_000;
    /// <summary>In 100 ns: what is kept, and from when on something is missing.</summary>
    const long Reserve = 10_000_000, Missing = 100_000, Longest = 100_000_000;
    readonly AudioClient _client;
    readonly AudioCaptureClient _capture;
    readonly Action<ReadOnlyMemory<short>> _played;
    readonly Thread _thread;
    volatile bool _stop;

    /// <summary>Why it has ended.</summary>
    public volatile Exception? Problem;
    /// <summary>In ms, since the start.</summary>
    public double Lost { get; private set; }
    /// <summary>For the test: does nothing for so many ms.</summary>
    internal int Stall;

    public Loopback(MMDevice speakers, Action<ReadOnlyMemory<short>> played)
    {
        _played = played;
        _client = speakers.AudioClient;
        try
        {
            _client.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.Loopback | AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality,
                Reserve, 0, new WaveFormat(Rate, 16, 1), Guid.Empty);
            _capture = _client.AudioCaptureClient;
            _client.Start();
        }
        catch
        {
            _client.Dispose();
            throw;
        }
        _thread = new Thread(Run) { IsBackground = true, Name = "speakers", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    void Run()
    {
        try
        {
            long expected = 0;
            while (!_stop)
            {
                Thread.Sleep(10);
                if (Interlocked.Exchange(ref Stall, 0) is int ms and > 0) Thread.Sleep(ms);
                while (!_stop && _capture.GetNextPacketSize() > 0)
                {
                    IntPtr data = _capture.GetBuffer(out int frames, out AudioClientBufferFlags flags, out _, out long at);
                    var sound = new short[frames];
                    if (frames > 0 && (flags & AudioClientBufferFlags.Silent) == 0) Marshal.Copy(data, sound, 0, frames);
                    _capture.ReleaseBuffer(frames);
                    if (frames == 0) continue;
                    bool known = (flags & AudioClientBufferFlags.TimestampError) == 0 && at > 0;
                    if (known && expected > 0 && at - expected is > Missing and < Longest)
                    {
                        var silence = new short[(at - expected) * Rate / 10_000_000];
                        Lost += silence.Length * 1000.0 / Rate;
                        Store.Log($"{silence.Length * 1000 / Rate} ms of the speakers' sound were lost, and silence is put there");
                        _played(silence);
                    }
                    long length = frames * 10_000_000L / Rate;
                    expected = known ? at + length : expected > 0 ? expected + length : 0;
                    _played(sound);
                }
            }
        }
        catch (Exception e) { Problem = _stop ? null : new IOException("the speakers changed: " + e.Message, e); }
    }

    public void Dispose()
    {
        _stop = true;
        if (Thread.CurrentThread != _thread) _thread.Join(2_000);
        try { _client.Stop(); } catch (COMException) { /* the speakers are gone */ }
        _client.Dispose();
    }
}
