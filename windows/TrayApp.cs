using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Media;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace HeyClaude;

sealed class TrayApp : ApplicationContext
{
    readonly Settings _settings = Settings.Load();
    readonly Listener _listener;
    readonly MainWindow _window;
    readonly NotifyIcon _tray;
    readonly ToolStripMenuItem _toggle;
    readonly Icon _onIcon = DrawIcon(Color.FromArgb(46, 125, 91)), _offIcon = DrawIcon(Color.FromArgb(120, 120, 120));
    readonly SoundPlayer _chime = new(MakeChime());
    readonly RegisteredWaitHandle _showWait;

    public TrayApp(bool quiet, EventWaitHandle show)
    {
        ClaudeApp.Repair();
        _listener = new Listener(_settings);
        _window = new MainWindow(_listener, _settings, _onIcon, ExitThread);
        _ = _window.Handle; // lets other threads post to it before it's shown

        _toggle = new ToolStripMenuItem("Listening", null, (_, _) => _listener.SetOn(!_listener.On));
        var menu = new ContextMenuStrip();
        menu.Items.Add(_toggle);
        menu.Items.Add("Open Hey Claude Beta", null, (_, _) => ShowWindow());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => ExitThread());
        _tray = new NotifyIcon { Icon = _offIcon, ContextMenuStrip = menu, Visible = true };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowWindow(); };

        _listener.Changed += () => Post(Refresh);
        _listener.Notice += text => Post(() => _tray.ShowBalloonTip(5000, "Hey Claude Beta", text, ToolTipIcon.Info));
        _listener.VoiceStarted += () => { if (_settings.Chime) _chime.Play(); };
        SystemEvents.SessionSwitch += OnSession;
        SystemEvents.SessionEnded += OnEnd;
        _showWait = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => Post(ShowWindow), null, -1, false);

        Store.Log("Started " + Application.ProductVersion);
        _listener.SetOn(true);
        if (!quiet) ShowWindow();
    }

    void Post(Action action)
    {
        try { if (_window.IsHandleCreated) _window.BeginInvoke(action); }
        catch (InvalidOperationException) { /* closing down */ }
    }

    void Refresh()
    {
        if (_ended) return;
        _toggle.Checked = _listener.On;
        _tray.Icon = _listener.On ? _onIcon : _offIcon;
        string text = "Hey Claude Beta: " + _listener.Status;
        _tray.Text = text.Length > 63 ? text[..63] : text;
        _window.RefreshState();
    }

    void ShowWindow()
    {
        _window.Show();
        if (_window.WindowState == FormWindowState.Minimized) _window.WindowState = FormWindowState.Normal;
        _window.Activate();
    }

    void OnSession(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock) _listener.SetLocked(true);
        else if (e.Reason == SessionSwitchReason.SessionUnlock) _listener.SetLocked(false);
    }

    /// <summary>Windows shuts down. Claude must not start next time with a microphone that nobody fills.</summary>
    void OnEnd(object sender, SessionEndedEventArgs e) => _listener.EndEcho();

    bool _ended;

    protected override void ExitThreadCore()
    {
        _ended = true;
        SystemEvents.SessionSwitch -= OnSession;
        SystemEvents.SessionEnded -= OnEnd;
        _showWait.Unregister(null);
        _tray.Visible = false;
        _tray.Dispose();
        _listener.Dispose();
        base.ExitThreadCore();
    }

    /// <summary>A microphone on a round background.</summary>
    static Icon DrawIcon(Color back)
    {
        using var bitmap = new Bitmap(32, 32);
        using (Graphics g = Graphics.FromImage(bitmap))
        using (var fill = new SolidBrush(back))
        using (var pen = new Pen(Color.White, 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.FillEllipse(fill, 0, 0, 31, 31);
            g.FillEllipse(Brushes.White, 12, 6, 8, 8);
            g.FillRectangle(Brushes.White, 12, 10, 8, 5);
            g.FillEllipse(Brushes.White, 12, 11, 8, 8);
            g.DrawArc(pen, 8.5f, 8, 15, 14, 0, 180);
            g.DrawLine(pen, 16, 22, 16, 26);
        }
        return Icon.FromHandle(bitmap.GetHicon());
    }

    /// <summary>Two short soft notes, made here so there's no sound file to ship.</summary>
    static MemoryStream MakeChime()
    {
        const int rate = 22050, count = rate * 24 / 100;
        var m = new MemoryStream();
        var w = new BinaryWriter(m);
        w.Write("RIFF"u8); w.Write(36 + count * 2); w.Write("WAVEfmt "u8);
        w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(count * 2);
        for (int i = 0; i < count; i++)
        {
            int half = count / 2;
            double t = (double)(i % half) / half;
            double tone = Math.Sin(2 * Math.PI * (i < half ? 660 : 880) * i / rate);
            w.Write((short)(tone * Math.Sin(Math.PI * t) * 5000));
        }
        m.Position = 0;
        return m;
    }
}
