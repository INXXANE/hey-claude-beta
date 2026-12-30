using System;
using System.Reflection;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace HeyClaude;

/// <summary>
/// The microphone as it is. Many laptops change its sound before apps get it, for example to suppress noise, and then
/// the echo of the speakers can't be recognised any more. Windows gives it to those who ask for it. 16 kHz mono.
/// </summary>
sealed class RawMicrophone : IDisposable
{
    const int Raw = 1, Other = 0;
    readonly WasapiCapture _capture;
    public volatile bool Ended;

    public RawMicrophone(MMDevice microphone, Action<short[]> heard)
    {
        _capture = new WasapiCapture(microphone, true, 40) { WaveFormat = new WaveFormat(16_000, 16, 1) };
        try
        {
            AskForRaw(_capture);
            _capture.DataAvailable += (_, e) => { if (e.BytesRecorded > 0) heard(MemoryMarshal.Cast<byte, short>(e.Buffer.AsSpan(0, e.BytesRecorded)).ToArray()); };
            _capture.RecordingStopped += (_, _) => Ended = true;
            _capture.StartRecording();
        }
        catch
        {
            _capture.Dispose();
            throw;
        }
    }

    /// <summary>NAudio can do that only for other kinds of apps, so this asks its audio client directly. Before it starts.</summary>
    static void AskForRaw(WasapiCapture capture)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        object client = typeof(WasapiCapture).GetField("audioClient", hidden)?.GetValue(capture) ?? throw new NotSupportedException("no audio client");
        object inner = typeof(AudioClient).GetField("audioClientInterface", hidden)?.GetValue(client) ?? throw new NotSupportedException("no audio client");
        var wanted = new Properties { Size = Marshal.SizeOf<Properties>(), Category = Other, Options = Raw };
        Marshal.ThrowExceptionForHR(((IAudioClient2)inner).SetClientProperties(ref wanted));
    }

    public void Dispose() => _capture.Dispose();

    [StructLayout(LayoutKind.Sequential)]
    struct Properties { public int Size, Offload, Category, Options; }

    [ComImport, Guid("726778CD-F60A-4eda-82DE-E47610CD78AA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient2
    {
        void Initialize();
        void GetBufferSize();
        void GetStreamLatency();
        void GetCurrentPadding();
        void IsFormatSupported();
        void GetMixFormat();
        void GetDevicePeriod();
        void Start();
        void Stop();
        void Reset();
        void SetEventHandle();
        void GetService();
        void IsOffloadCapable();
        [PreserveSig] int SetClientProperties(ref Properties properties);
    }
}
