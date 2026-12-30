using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace HeyClaude;

/// <summary>Shows what the app did, to copy or send when something is wrong.</summary>
sealed class LogWindow : Form
{
    const int MaxLink = 1_900;
    readonly TextBox _text = new() { Multiline = true, ReadOnly = true, WordWrap = false, ScrollBars = ScrollBars.Both, Dock = DockStyle.Fill, Font = new Font("Consolas", 9.5f), BackColor = SystemColors.Window };
    readonly Timer _timer = new() { Interval = 1_000 };
    (long, DateTime) _shown;

    public LogWindow(Icon icon)
    {
        Text = "Hey Claude Beta logs";
        Icon = icon;
        Font = new Font("Segoe UI", 10f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(720, 460);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;

        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Bottom, Padding = new Padding(8) };
        void Add(string text, Action action)
        {
            var b = new Button { Text = text, AutoSize = true, Padding = new Padding(8, 3, 8, 3) };
            b.Click += (_, _) =>
            {
                try { action(); }
                catch (Exception e) { MessageBox.Show(this, "That didn't work.\n\n" + e.Message, "Hey Claude Beta", MessageBoxButtons.OK, MessageBoxIcon.Information); }
            };
            buttons.Controls.Add(b);
        }
        Add("Copy", () => { if (_text.TextLength > 0) Clipboard.SetText(_text.Text); });
        Add("Send by email", Send);
        Add("Show file", () => Process.Start("explorer.exe", $"/select,\"{Store.LogPath}\""));
        Add("Clear", () => { File.WriteAllText(Store.LogPath, ""); ShowLog(); });
        var note = new Label { Text = "What the app did and when. Never what you said.", AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(8) };
        Controls.Add(_text);
        Controls.Add(buttons);
        Controls.Add(note);

        _timer.Tick += (_, _) => ShowLog();
        Load += (_, _) => { ShowLog(); _timer.Start(); };
        FormClosed += (_, _) => _timer.Dispose();
    }

    void ShowLog()
    {
        var info = new FileInfo(Store.LogPath);
        if (!info.Exists || _shown == (info.Length, info.LastWriteTimeUtc)) return;
        _shown = (info.Length, info.LastWriteTimeUtc);
        _text.Text = Store.ReadLog();
        _text.SelectionStart = _text.TextLength;
        _text.ScrollToCaret();
    }

    /// <summary>A mail link can't hold a long log, so it gets the newest lines that fit.</summary>
    void Send()
    {
        const string start = "mailto:?subject=Hey%20Claude%20log&body=";
        string body = "";
        string[] lines = _text.Lines;
        for (int i = lines.Length - 1; i >= 0; i--)
        {
            string more = Uri.EscapeDataString(lines[i] + "\r\n") + body;
            if (start.Length + more.Length > MaxLink) break;
            body = more;
        }
        Process.Start(new ProcessStartInfo(start + body) { UseShellExecute = true });
    }
}
