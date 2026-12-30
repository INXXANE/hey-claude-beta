using System;
using System.Linq;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace HeyClaude;

/// <summary>What Settings > Sound > Volume mixer does for the devices of one app (flow 0: speakers, 1: microphone). Not public, but the same in all of Windows 11.</summary>
static class AppMicrophone
{
    // After IUnknown (3), IInspectable (3) and 19 others.
    const int SetSlot = 25, GetSlot = 26;
    const string Before = @"\\?\SWD#MMDEVAPI#", After = "#{2eef81be-33fa-4800-9670-1cd474972c3f}";
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int SetEndpoint(IntPtr self, uint process, int flow, int role, IntPtr id);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetEndpoint(IntPtr self, uint process, int flow, int role, out IntPtr id);

    static IntPtr s_factory;
    static IntPtr Factory
    {
        get
        {
            if (s_factory != IntPtr.Zero) return s_factory;
            RoInitialize(1);
            IntPtr name = Text("Windows.Media.Internal.AudioPolicyConfig");
            try
            {
                // Windows 11 and late Windows 10, then older ones.
                foreach (string id in new[] { "ab3d4648-e242-459f-b02f-541c70306324", "2a59116d-6c4f-45e0-a74f-707e3fef9258" })
                {
                    var iid = new Guid(id);
                    if (RoGetActivationFactory(name, ref iid, out s_factory) >= 0) return s_factory;
                }
                s_factory = IntPtr.Zero;
                throw new NotSupportedException("this Windows can't give one app its own microphone");
            }
            finally { WindowsDeleteString(name); }
        }
    }

    static T Method<T>(int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(Factory), slot * IntPtr.Size));

    static IntPtr Text(string s)
    {
        Marshal.ThrowExceptionForHR(WindowsCreateString(s, s.Length, out IntPtr text));
        return text;
    }

    /// <summary>Null for the usual one. Windows remembers it for the app, also after a restart.</summary>
    public static bool Set(uint process, string? id, int flow = 1)
    {
        IntPtr text = id == null ? IntPtr.Zero : Text(Before + id + After);
        try
        {
            bool good = true;
            for (int role = 0; role < 3; role++) good &= Method<SetEndpoint>(SetSlot)(Factory, process, flow, role, text) >= 0 || role == 2;
            return good;
        }
        finally { if (text != IntPtr.Zero) WindowsDeleteString(text); }
    }

    public static string? Get(uint process, int flow = 1)
    {
        if (Method<GetEndpoint>(GetSlot)(Factory, process, flow, 0, out IntPtr text) < 0 || text == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUni(WindowsGetStringRawBuffer(text, out _)); }
        finally { WindowsDeleteString(text); }
    }

    [DllImport("combase.dll")] static extern int RoInitialize(int type);
    [DllImport("combase.dll")] static extern int RoGetActivationFactory(IntPtr name, ref Guid iid, out IntPtr factory);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] static extern int WindowsCreateString(string s, int length, out IntPtr text);
    [DllImport("combase.dll")] static extern int WindowsDeleteString(IntPtr text);
    [DllImport("combase.dll")] static extern IntPtr WindowsGetStringRawBuffer(IntPtr text, out uint length);
}

/// <summary>What Settings > Sound does when the user chooses a device. Not public either.</summary>
static class DefaultDevice
{
    public static void Set(string id, Role role) => Marshal.ThrowExceptionForHR(((IPolicyConfig)new PolicyConfig()).SetDefaultEndpoint(id, role));

    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")] class PolicyConfig { }

    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        void GetMixFormat();
        void GetDeviceFormat();
        void ResetDeviceFormat();
        void SetDeviceFormat();
        void GetProcessingPeriod();
        void SetProcessingPeriod();
        void GetShareMode();
        void SetShareMode();
        void GetPropertyValue();
        void SetPropertyValue();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, Role role);
    }
}
