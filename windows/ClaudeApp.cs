using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;

namespace HeyClaude;

/// <summary>
/// Starts voice mode in the Claude app without showing it. Windows lets screen readers press
/// buttons in other apps; this uses the same way. While that happens Claude's window is fully
/// transparent, and afterwards everything goes back to how it was.
/// </summary>
static class ClaudeApp
{
    public enum Outcome { Started, AlreadyOn, NotRunning, NoButton, Failed }

    // The build's own test points this at a stand-in window.
    public static readonly string ProcessName = Environment.GetEnvironmentVariable("HEYCLAUDE_TEST_PROCESS") ?? "claude";
    public static bool Testing => TestTitle != null;
    static readonly string? TestTitle = Environment.GetEnvironmentVariable("HEYCLAUDE_TEST_TITLE");

    // Whole names only, so a chat called "voice something" is never pressed.
    static readonly Regex StartName = new(
        @"^((use|start|open|enter|turn on|begin) )?voice( mode| chat| conversation| call)?$|^talk (with|to) claude$|^start (a )?(voice )?(call|conversation)$",
        RegexOptions.IgnoreCase);
    /// <summary>Voice mode is on, but its microphone is off.</summary>
    static readonly Regex ResumeName = new(@"^(turn on|switch on|enable|unmute)( the| your| my)? (microphone|mic)\b.{0,12}$|^unmute( yourself)?$", RegexOptions.IgnoreCase);
    static readonly Regex MuteName = new(@"^(turn off|switch off|disable|mute)( the| your| my)? (microphone|mic)\b.{0,12}$|^mute( yourself)?$", RegexOptions.IgnoreCase);
    static readonly Regex EndName = new(@"^(stop|end|exit|leave|close) (voice|call|conversation)( mode| chat)?$", RegexOptions.IgnoreCase);
    static bool IsOn(string name) => MuteName.IsMatch(name) || EndName.IsMatch(name);

    static readonly object Lock = new();

    public static Outcome StartVoice()
    {
        lock (Lock)
        {
            try { return Run(true); }
            catch (Exception e)
            {
                Store.Log("Starting voice failed: " + e);
                return Outcome.Failed;
            }
        }
    }

    /// <summary>Turns Claude's microphone off. Never ends voice mode: that is the user's to do.</summary>
    public static bool StopListening()
    {
        lock (Lock)
        {
            try { return FindWindow() != IntPtr.Zero && Run(false) == Outcome.Started; }
            catch (Exception e)
            {
                Store.Log("Turning the microphone off failed: " + e);
                return false;
            }
        }
    }

    public enum Voice { Unknown, Closed, Muted, On }

    /// <summary>Whether voice mode is open, with the microphone on or off. Null if its buttons can't be read.</summary>
    public static bool? VoiceIsOpen() => VoiceNow() switch { Voice.Unknown => null, Voice.Closed => false, _ => true };

    /// <summary>What Claude's buttons say.</summary>
    public static Voice VoiceNow()
    {
        lock (Lock)
        {
            try
            {
                IntPtr window = FindWindow();
                if (window == IntPtr.Zero) return Voice.Unknown;
                WakeAccessibility(window);
                string[] names = Buttons(window).Select(NameOf).ToArray();
                // While the microphone is off, the button that ends voice mode is still there.
                if (names.Any(ResumeName.IsMatch)) return Voice.Muted;
                if (names.Any(IsOn)) return Voice.On;
                return names.Any(StartName.IsMatch) ? Voice.Closed : Voice.Unknown;
            }
            catch (Exception e) when (e is ElementNotAvailableException or COMException or InvalidOperationException) { return Voice.Unknown; }
        }
    }

    /// <summary>Whether the user is clicking or typing in Claude's window right now.</summary>
    public static bool InUse()
    {
        var last = new LASTINPUT { size = 8 };
        if (!GetLastInputInfo(ref last) || unchecked((uint)Environment.TickCount - last.time) > 300) return false;
        return IsClaude(GetForegroundWindow()) || GetCursorPos(out POINT at) && IsClaude(WindowFromPoint(at));
    }

    public static bool Running
    {
        get
        {
            Process[] all = Process.GetProcessesByName(ProcessName);
            foreach (Process p in all) p.Dispose();
            return all.Length > 0;
        }
    }

    static bool IsClaude(IntPtr window)
    {
        if (window == IntPtr.Zero) return false;
        try
        {
            using Process p = Process.GetProcessById((int)Owner(window));
            return p.ProcessName.Equals(ProcessName, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; }
    }

    [StructLayout(LayoutKind.Sequential)] struct LASTINPUT { public uint size, time; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUT info);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT at);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT at);

    /// <summary>Turns Claude's microphone on again in a voice mode that is still open. Never starts a new one.</summary>
    public static Outcome ListenAgain()
    {
        lock (Lock)
        {
            try { return FindWindow() == IntPtr.Zero ? Outcome.NotRunning : Run(true, again: true); }
            catch (Exception e)
            {
                Store.Log("Turning the microphone on failed: " + e);
                return Outcome.Failed;
            }
        }
    }

    /// <summary>Presses the button that turns listening on or off.</summary>
    static Outcome Run(bool turnOn, bool again = false)
    {
        var clock = Stopwatch.StartNew();
        IntPtr before = GetForegroundWindow();
        IntPtr window = FindWindow();
        bool launched = false;
        if (window == IntPtr.Zero)
        {
            if (!Launch()) return Outcome.NotRunning;
            launched = true;
            window = WaitForWindow(25);
            if (window == IntPtr.Zero) return Outcome.NotRunning;
        }

        // Already in front of the user: just press the button.
        bool inFront = !launched && Owner(before) == Owner(window) && !IsIconic(window) && IsWindowVisible(window);
        PLACEMENT place = GetPlace(window);
        bool wasAway = launched || IsIconic(window) || !IsWindowVisible(window);
        bool wasLayered = (GetWindowLong(window, GWL_EXSTYLE) & WS_EX_LAYERED) != 0;
        bool on = false, opened = false;
        try
        {
            if (!inFront)
            {
                MakeTransparent(window);
                // A closed window is only hidden. If it's shown from outside, Claude still takes it for hidden and
                // draws nothing, so it looks stuck and no button works. Only Claude itself can open it properly.
                if (!launched && !IsWindowVisible(window) && !IsIconic(window)) OpenByItself(window);
                if (wasAway) ShowWindow(window, SW_SHOWNOACTIVATE);
                Raise(window);
            }
            AutomationElement? button = WaitForButton(window, turnOn, launched ? 20 : again ? 2 : 6, out bool already, out bool empty, again);
            // Opening a link makes Claude show itself properly, whatever state its window was in.
            bool fresh = launched;
            if (empty && turnOn && !again && !launched && Launch())
            {
                fresh = true;
                button = WaitForButton(window, turnOn, 15, out already, out _);
            }
            if (already) return Outcome.AlreadyOn;
            if (button == null) return Outcome.NoButton;
            string name = NameOf(button); // one of a few fixed names, or it wouldn't have been found
            if (!Press(button)) return Outcome.NoButton;
            long pressed = clock.ElapsedMilliseconds;
            if (!turnOn || ResumeName.IsMatch(name)) Hush.Pressed();

            // Pressing makes Claude the active window. Hand that back at once, so typing isn't lost.
            int returned = 0;
            long nextReturn = 0;
            long nextLook = pressed + 250, lastPress = pressed;
            // While Claude is still opening, its button is there before it does anything. So press it until it works.
            // An open Claude can ignore the first press too. Then its window is opened for the user to see, and pressed once more.
            long nextOpen = pressed + (fresh ? 10_000 : 2_800);
            long nextPress = pressed + (fresh ? 2_500 : 5_500);
            long limit = pressed + (fresh ? 20_000 : 4_000);
            int presses = 1;
            while (clock.ElapsedMilliseconds < limit)
            {
                if (turnOn && !on && !inFront && !opened && clock.ElapsedMilliseconds >= nextOpen)
                {
                    nextOpen = clock.ElapsedMilliseconds + 500;
                    // While it connects its button is another one, and that only needs patience.
                    if (StillOff(window) != null)
                    {
                        Store.Log($"Nothing happened after {clock.ElapsedMilliseconds - pressed} ms, so Claude's window is opened; {Describe(window)}");
                        opened = true;
                        OpenByItself(window);
                        Open(window, wasLayered);
                        nextPress = Math.Max(nextPress, clock.ElapsedMilliseconds + 2_500);
                        limit = Math.Max(limit, clock.ElapsedMilliseconds + 6_000);
                    }
                }
                if (turnOn && !on && presses < (fresh ? 6 : 2) && clock.ElapsedMilliseconds >= nextPress)
                {
                    nextPress = clock.ElapsedMilliseconds + 2_500;
                    if (StillOff(window) is AutomationElement same && Press(same))
                    {
                        presses++;
                        lastPress = clock.ElapsedMilliseconds;
                        returned = 0;
                        if (!fresh) limit = clock.ElapsedMilliseconds + 4_000;
                    }
                }
                if (!inFront && !opened && Owner(GetForegroundWindow()) == Owner(window) && returned < 20 && clock.ElapsedMilliseconds >= nextReturn)
                {
                    returned++;
                    // Windows needs a moment for it, so the next try waits a little.
                    nextReturn = clock.ElapsedMilliseconds + 40;
                    GiveFocus(before);
                    ToTop(window);
                }
                if (!on && clock.ElapsedMilliseconds >= nextLook)
                {
                    on = Is(window, turnOn);
                    nextLook = clock.ElapsedMilliseconds + 150;
                }
                // As long as it connects, its window has to be drawn.
                if (turnOn && !on && !inFront && clock.ElapsedMilliseconds > limit - 200 && clock.ElapsedMilliseconds < pressed + 12_000 && StillOff(window) == null)
                    limit = clock.ElapsedMilliseconds + 1_000;
                // Stay a moment longer in case the window asks for focus once more.
                if (on && clock.ElapsedMilliseconds > lastPress + 900) break;
                Thread.Sleep(15);
            }
            if (!turnOn)
                Store.Log("Buttons after pressing: " + string.Join(", ", Buttons(window).Select(NameOf).Where(n => n.Length < 40 && (Hint.IsMatch(n) || EndName.IsMatch(n))).Take(8)));
            Store.Log($"{(turnOn ? "Voice" : "Microphone off")} pressed (“{name}”) after {pressed} ms, on={on} after {clock.ElapsedMilliseconds} ms, focus returned {returned}x{(presses > 1 ? $", {presses} presses" : "")}, {(inFront ? "in front" : launched ? "started" : wasAway ? "was minimised" : "was behind")}{(opened ? ", window opened" : "")}");
            if (on || !turnOn) return on ? Outcome.Started : Outcome.Failed;
        }
        finally
        {
            if (!inFront && !opened)
            {
                NotOnTop(window);
                if (wasAway)
                {
                    place.showCmd = SW_SHOWMINNOACTIVE;
                    SetWindowPlacement(window, ref place);
                    // Let the minimise animation end before the window becomes opaque again.
                    Thread.Sleep(300);
                }
                for (int i = 0; i < 10 && Owner(GetForegroundWindow()) == Owner(window); i++)
                {
                    GiveFocus(before);
                    Thread.Sleep(30);
                }
                if (Owner(GetForegroundWindow()) == Owner(window)) Store.Log("Claude's window kept the keyboard");
                MakeOpaque(window, wasLayered);
            }
        }
        // Voice mode can take longer to connect. That is no failure: the user is already waiting to speak.
        long until = Math.Max(25_000, clock.ElapsedMilliseconds + 5_000);
        while (clock.ElapsedMilliseconds < until)
        {
            Thread.Sleep(250);
            if (!Is(window, true)) continue;
            Store.Log($"Voice is on after {clock.ElapsedMilliseconds} ms");
            return Outcome.Started;
        }
        Store.Log("Buttons after pressing: " + string.Join(", ", Buttons(window).Select(NameOf).Where(n => n.Length < 40 && (Hint.IsMatch(n) || EndName.IsMatch(n))).Take(8)));
        return Outcome.Failed;
    }

    /// <summary>The button that starts voice mode, if pressing it has done nothing at all: Claude isn't recording either.</summary>
    static AutomationElement? StillOff(IntPtr window)
    {
        try
        {
            using (var sound = new OtherSound()) if (sound.ClaudeListens() != null) return null;
            AutomationElement[] buttons = Buttons(window).ToArray();
            if (buttons.Any(b => IsOn(NameOf(b)) || ResumeName.IsMatch(NameOf(b)))) return null;
            return buttons.FirstOrDefault(b => StartName.IsMatch(NameOf(b)) && b.Current.IsEnabled);
        }
        catch (ElementNotAvailableException) { return null; /* the page is changing */ }
    }

    /// <summary>Whether Claude listens, by its buttons.</summary>
    static bool Is(IntPtr window, bool on)
    {
        string[] names = Buttons(window).Select(NameOf).ToArray();
        return on ? names.Any(IsOn) && !names.Any(ResumeName.IsMatch) : !names.Any(MuteName.IsMatch);
    }

    /// <summary>If this app was stopped halfway, Claude could still be transparent. Undo that.</summary>
    public static void Repair()
    {
        IntPtr window = FindWindow();
        if (window != IntPtr.Zero && IsHidden(window))
        {
            NotOnTop(window);
            MakeOpaque(window, false);
            Store.Log("Made Claude's window visible again");
        }
    }

    /// <summary>
    /// Has Windows start something. It can keep the caller waiting without end, for example with a question of its
    /// own, and then this app would stay deaf. So after a while it goes on without the answer.
    /// </summary>
    static void Ask(ProcessStartInfo start)
    {
        Exception? problem = null;
        var thread = new Thread(() =>
        {
            try { Process.Start(start)?.Dispose(); }
            catch (Exception e) { problem = e; }
        }) { IsBackground = true, Name = "start" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(5_000)) Store.Log("Windows hasn't answered for 5 s");
        else if (problem != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(problem).Throw();
    }

    static bool Launch()
    {
        try
        {
            Store.Log("Starting Claude by a link");
            Ask(new ProcessStartInfo("claude://claude.ai/new") { UseShellExecute = true });
            return true;
        }
        catch (Exception e)
        {
            Store.Log("Can't start Claude: " + e.Message);
            return false;
        }
    }

    /// <summary>
    /// Asks Claude to open its window, the way it does when the user starts it once more. Unlike <see cref="Launch"/>
    /// that keeps the chat that is open.
    /// </summary>
    static void OpenByItself(IntPtr window)
    {
        var clock = Stopwatch.StartNew();
        string way = "its app";
        try
        {
            using Process p = Process.GetProcessById((int)Owner(window));
            var id = new StringBuilder(512);
            int size = id.Capacity;
            // An app from the store can only be started by its name.
            ProcessStartInfo start = GetApplicationUserModelId(p.Handle, ref size, id) == 0
                ? new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{id}")
                : new ProcessStartInfo(p.MainModule!.FileName) { UseShellExecute = true };
            Ask(start);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException)
        {
            way = "a link, because: " + e.Message;
            Launch();
        }
        while (!IsWindowVisible(window) && clock.ElapsedMilliseconds < 5_000) Thread.Sleep(20);
        if (!IsWindowVisible(window) && way == "its app")
        {
            way = "a link";
            Launch();
            while (!IsWindowVisible(window) && clock.ElapsedMilliseconds < 10_000) Thread.Sleep(20);
        }
        Store.Log($"Claude opened its window by {way}, shown={IsWindowVisible(window)} after {clock.ElapsedMilliseconds} ms");
    }

    static IntPtr WaitForWindow(int seconds)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            IntPtr w = FindWindow();
            if (w != IntPtr.Zero) return w;
            Thread.Sleep(200);
        }
        return IntPtr.Zero;
    }

    /// <summary>
    /// Claude's main window, minimised or hidden or not. Claude also has see-through windows that lie on
    /// top of others, with the same title and often larger, but only the main one has an edge to resize it by.
    /// </summary>
    static IntPtr FindWindow()
    {
        var ids = new HashSet<uint>();
        foreach (Process p in Process.GetProcessesByName(ProcessName)) using (p) ids.Add((uint)p.Id);
        IntPtr best = IntPtr.Zero;
        long bestScore = 0;
        if (ids.Count > 0)
            EnumWindows((h, _) =>
            {
                if (!ids.Contains(Owner(h)) || !ClassOf(h).StartsWith("Chrome_WidgetWin")) return true;
                if ((GetWindowLong(h, GWL_STYLE) & WS_THICKFRAME) == 0 || ((GetWindowLong(h, GWL_EXSTYLE) & (WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE)) != 0 && !IsHidden(h))) return true;
                var title = new StringBuilder(256);
                GetWindowText(h, title, 256);
                if (title.Length == 0 || (TestTitle != null && !title.ToString().Contains(TestTitle))) return true;
                RECT r = GetPlace(h).normal;
                long score = (long)(r.R - r.L) * (r.B - r.T) * (IsWindowVisible(h) ? 4 : 1);
                if (score > bestScore) { bestScore = score; best = h; }
                return true;
            }, IntPtr.Zero);
        return best;
    }

    static AutomationElement? WaitForButton(IntPtr window, bool turnOn, int seconds, out bool already, out bool empty, bool again = false)
    {
        already = empty = false;
        var clock = Stopwatch.StartNew();
        string[] names = Array.Empty<string>();
        do
        {
            WakeAccessibility(window);
            try
            {
                AutomationElement[] buttons = Buttons(window).ToArray();
                names = buttons.Select(NameOf).ToArray();
                AutomationElement? First(Func<string, bool> fits) => buttons.Where((b, i) => fits(names[i]) && b.Current.IsEnabled).FirstOrDefault();
                AutomationElement? wanted = turnOn ? First(ResumeName.IsMatch) ?? (again ? null : First(StartName.IsMatch)) : First(MuteName.IsMatch);
                if (wanted != null) return wanted;
                if (turnOn ? names.Any(IsOn) : names.Any(ResumeName.IsMatch)) { already = true; return null; }
            }
            catch (ElementNotAvailableException) { /* the page changed while reading it */ }
            Thread.Sleep(100);
        } while (clock.Elapsed.TotalSeconds < seconds);
        empty = names.Length == 0;
        // Only names that could be about voice, because others can be titles of chats.
        string close = string.Join(", ", names.Where(n => n.Length < 40 && (Hint.IsMatch(n) || EndName.IsMatch(n))).Take(5));
        Store.Log($"No {(turnOn ? "voice" : "microphone")} button among {names.Length} buttons{(close == "" ? "" : ", but: " + close)}; {Describe(window)}");
        return null;
    }

    static readonly Regex Hint = new("voice|microphone|\\bmic\\b|mute|dictat|talk|audio|speak", RegexOptions.IgnoreCase);

    static string Describe(IntPtr h)
    {
        RECT r = GetPlace(h).normal;
        return $"window {r.R - r.L}x{r.B - r.T}, style {GetWindowLong(h, GWL_STYLE):X}/{GetWindowLong(h, GWL_EXSTYLE):X}, shown={IsWindowVisible(h)}, minimised={IsIconic(h)}, on top={IsOnTop(h)}";
    }

    static IEnumerable<AutomationElement> Buttons(IntPtr window) => AutomationElement.FromHandle(window)
        .FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button))
        .Cast<AutomationElement>();

    static string NameOf(AutomationElement e)
    {
        try { return e.Current.Name?.Trim() ?? ""; }
        catch (ElementNotAvailableException) { return ""; }
    }

    static bool Press(AutomationElement button)
    {
        if (button.TryGetCurrentPattern(InvokePattern.Pattern, out object invoke)) ((InvokePattern)invoke).Invoke();
        else if (button.TryGetCurrentPattern(TogglePattern.Pattern, out object toggle)) ((TogglePattern)toggle).Toggle();
        else return false;
        return true;
    }

    /// <summary>Chromium only lists its buttons once something asks for them, as a screen reader does.</summary>
    static void WakeAccessibility(IntPtr window)
    {
        SendMessageTimeout(window, WM_GETOBJECT, IntPtr.Zero, new IntPtr(-25), 2, 1000, out _);
        EnumChildWindows(window, (h, _) =>
        {
            if (ClassOf(h).StartsWith("Chrome_RenderWidgetHostHWND"))
            {
                SendMessageTimeout(h, WM_GETOBJECT, IntPtr.Zero, new IntPtr(1), 2, 1000, out _);
                SendMessageTimeout(h, WM_GETOBJECT, IntPtr.Zero, new IntPtr(-4), 2, 1000, out _);
            }
            return true;
        }, IntPtr.Zero);
    }

    static void GiveFocus(IntPtr target)
    {
        if (target == IntPtr.Zero || !IsWindow(target)) target = GetShellWindow();
        uint me = GetCurrentThreadId();
        uint front = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        bool joined = front != 0 && front != me && AttachThreadInput(me, front, true);
        bool done = SetForegroundWindow(target);
        if (joined) AttachThreadInput(me, front, false);
        if (done && GetForegroundWindow() == target) return;
        // Windows allows it for the app that had the last input. A mouse movement of nothing counts as that.
        mouse_event(1, 0, 0, 0, IntPtr.Zero);
        SetForegroundWindow(target);
    }

    static void MakeTransparent(IntPtr h)
    {
        SetWindowLong(h, GWL_EXSTYLE, GetWindowLong(h, GWL_EXSTYLE) | WS_EX_LAYERED | WS_EX_TRANSPARENT);
        SetLayeredWindowAttributes(h, 0, 0, LWA_ALPHA);
    }

    static void MakeOpaque(IntPtr h, bool keepLayered)
    {
        SetLayeredWindowAttributes(h, 0, 255, LWA_ALPHA);
        SetWindowLong(h, GWL_EXSTYLE, GetWindowLong(h, GWL_EXSTYLE) & ~(WS_EX_TRANSPARENT | (keepLayered ? 0 : WS_EX_LAYERED)));
    }

    /// <summary>Whether this app has made Claude's window see-through.</summary>
    static bool IsHidden(IntPtr h) => (GetWindowLong(h, GWL_EXSTYLE) & WS_EX_LAYERED) != 0
        && GetLayeredWindowAttributes(h, out _, out byte alpha, out uint flags) && (flags & LWA_ALPHA) != 0 && alpha == 0;

    /// <summary>
    /// Claude waits with a call while its window is minimised or completely covered, because Chromium stops drawing it
    /// then. So for the moment of pressing, the window lies above all others: see-through, also for the mouse.
    /// </summary>
    static void ToTop(IntPtr h) => SetWindowPos(h, new IntPtr(-1), 0, 0, 0, 0, 0x13);

    /// <summary>The same, and makes sure of it: Windows can ignore that from an app that isn't in front itself.</summary>
    static void Raise(IntPtr h)
    {
        ToTop(h);
        if (IsOnTop(h)) return;
        uint me = GetCurrentThreadId(), front = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        bool joined = front != 0 && front != me && AttachThreadInput(me, front, true);
        ToTop(h);
        if (joined) AttachThreadInput(me, front, false);
        bool helped = IsOnTop(h);
        if (!helped)
        {
            // Windows allows it only for the window in front. So it is that for a moment, still see-through.
            IntPtr before = GetForegroundWindow();
            GiveFocus(h);
            ToTop(h);
            for (int i = 0; i < 20 && !IsOnTop(h); i++) { Thread.Sleep(10); ToTop(h); }
            GiveFocus(before);
        }
        Store.Log($"Claude's window didn't come to the top at once; {(helped ? "it did the second time" : $"in front for a moment, on top={IsOnTop(h)}")}");
    }

    static bool IsOnTop(IntPtr h) => (GetWindowLong(h, GWL_EXSTYLE) & 8) != 0;

    /// <summary>Among the normal windows again, behind all of them.</summary>
    static void NotOnTop(IntPtr h)
    {
        SetWindowPos(h, new IntPtr(-2), 0, 0, 0, 0, 0x13);
        ToBottom(h);
    }

    /// <summary>In front of the user, as if they had opened it.</summary>
    static void Open(IntPtr h, bool keepLayered)
    {
        SetWindowPos(h, new IntPtr(-2), 0, 0, 0, 0, 0x13);
        MakeOpaque(h, keepLayered);
        GiveFocus(h);
    }

    static void ToBottom(IntPtr h) => SetWindowPos(h, new IntPtr(1), 0, 0, 0, 0, 0x13);
    static uint Owner(IntPtr h) { GetWindowThreadProcessId(h, out uint pid); return pid; }
    static string ClassOf(IntPtr h) { var s = new StringBuilder(256); GetClassName(h, s, 256); return s.ToString(); }
    static PLACEMENT GetPlace(IntPtr h)
    {
        var p = new PLACEMENT { length = Marshal.SizeOf<PLACEMENT>() };
        GetWindowPlacement(h, ref p);
        return p;
    }

    const int SW_SHOWNOACTIVATE = 4, SW_SHOWMINNOACTIVE = 7, GWL_EXSTYLE = -20, WS_EX_LAYERED = 0x80000,
        GWL_STYLE = -16, WS_THICKFRAME = 0x40000, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x8000000;
    const uint LWA_ALPHA = 2, WM_GETOBJECT = 0x3D;

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct PLACEMENT { public int length, flags, showCmd; public POINT min, max; public RECT normal; }
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h, EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, int x, int y, uint data, IntPtr extra);
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetApplicationUserModelId(IntPtr process, ref int size, StringBuilder id);
    [DllImport("user32.dll")] static extern bool GetWindowPlacement(IntPtr h, ref PLACEMENT p);
    [DllImport("user32.dll")] static extern bool SetWindowPlacement(IntPtr h, ref PLACEMENT p);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint f);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte a, uint f);
    [DllImport("user32.dll")] static extern bool GetLayeredWindowAttributes(IntPtr h, out uint key, out byte a, out uint f);
    [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, uint m, IntPtr w, IntPtr l, uint f, uint t, out IntPtr r);
}
