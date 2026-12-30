using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace HeyClaude;

sealed class MainWindow : Form
{
    readonly Listener _listener;
    readonly Settings _settings;
    readonly Label _status = new() { AutoSize = true, Font = new Font("Segoe UI Semibold", 14f) };
    readonly Label _hint = Text("");
    readonly ProgressBar _level = new() { Maximum = 100, Height = 10, Dock = DockStyle.Fill, Style = ProgressBarStyle.Continuous };
    readonly Button _toggle = MakeButton(), _train = MakeButton(), _forget = MakeButton(), _test = MakeButton(),
        _otherCode = MakeButton(), _compare = MakeButton(), _update = MakeButton(), _install = MakeButton(), _logs = MakeButton();
    readonly Label _trainText = Text("");
    readonly TrackBar _sensitivity = new() { Minimum = 0, Maximum = 100, TickFrequency = 10, Dock = DockStyle.Fill };
    readonly TrackBar _silence = new() { Minimum = 2, Maximum = 30, TickFrequency = 2, SmallChange = 1, LargeChange = 5, Dock = DockStyle.Fill, AccessibleName = "Seconds of silence" };
    readonly Label _silenceText = Text("");
    readonly CheckBox _startup = new() { AutoSize = true, Text = "Start with Windows" };
    readonly CheckBox _turns = new() { AutoSize = true, Text = "Turn music and videos down while we talk" };
    readonly CheckBox _link = new() { AutoSize = true, Text = "I use Hey Claude on more devices" };
    readonly Label _linkCode = new() { AutoSize = true, Font = new Font("Segoe UI Semibold", 16f), Margin = new Padding(3, 4, 3, 0) };
    readonly Label _linkState = Text(""), _compareText = Text("");
    readonly Label _updateText = Text($"You have version {Updater.Current}.");
    readonly CheckBox _echo = new() { AutoSize = true, Text = "Keep Claude from hearing itself" };
    readonly Button _echoSetup = MakeButton();
    readonly Label _echoText = Text("");
    readonly Control _linkButtons;
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 100 };

    // Both ways of hearing the phrase move together, from strict to eager.
    const float Strict = 0.7f, Eager = 0.1f, VoiceStrict = 0.8f, VoiceEager = 0.55f;

    readonly CheckBox _always = new() { AutoSize = true, Text = "Keep the call going, and start it again when Claude ends it" };
    readonly CheckBox _learn = new() { AutoSize = true, Text = "Learn new voices in the room" };
    readonly CheckBox _only = new() { AutoSize = true, Text = "Only voices that I allow may start Claude" };
    readonly TableLayoutPanel _people = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 4, Margin = new Padding(0, 4, 0, 0) };
    string _shown = "?";

    static new Label Text(string text) => new() { AutoSize = true, MaximumSize = new Size(400, 0), Text = text, Margin = new Padding(3, 3, 3, 6) };
    static Button MakeButton() => new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(8, 3, 8, 3) };

    public MainWindow(Listener listener, Settings settings, Icon icon, Action quit)
    {
        _listener = listener;
        _settings = settings;
        base.Text = "Hey Claude Beta";
        Icon = icon;
        Font = new Font("Segoe UI", 10f);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;

        var page = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Padding = new Padding(18) };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 420));
        void Heading(string t) => page.Controls.Add(new Label { AutoSize = true, Text = t, Font = new Font("Segoe UI Semibold", 11f), Margin = new Padding(3, 16, 3, 2) });
        page.Controls.Add(_status);
        page.Controls.Add(_hint);
        page.Controls.Add(_level);
        page.Controls.Add(Row(_toggle, _test));

        Heading("Your voice");
        page.Controls.Add(_trainText);
        page.Controls.Add(Row(_train, _forget));
        page.Controls.Add(Text("Paired devices share their training by themselves. Deleting it deletes it on all of them."));

        Heading("Who is speaking");
        page.Controls.Add(_learn);
        page.Controls.Add(Text("While this is on, every voice near the laptop gets a profile here, all the time and not only in calls. Only numbers are kept, on this laptop. "
            + "A profile without a name is deleted after a day. Give one a name only if that person is okay with it."));
        page.Controls.Add(_people);
        page.Controls.Add(_only);

        Heading("Sensitivity");
        page.Controls.Add(Text("Further right reacts more easily. Turn it down if it starts by itself."));
        page.Controls.Add(_sensitivity);

        Heading("Your devices");
        page.Controls.Add(_link);
        page.Controls.Add(Text("When several hear “Hey Claude”, only the closest one answers. To agree on that, they tell each other "
            + "over your Wi-Fi how loudly they heard you, and they share their voice training. No sound and no words, and nothing goes to the internet."));
        page.Controls.Add(_linkCode);
        page.Controls.Add(_linkState);
        page.Controls.Add(_compareText);
        page.Controls.Add(_linkButtons = Row(_compare, _otherCode));

        Heading("Options");
        page.Controls.Add(_startup);
        page.Controls.Add(_turns);
        page.Controls.Add(_silenceText);
        page.Controls.Add(_silence);

        Heading("Echo cancellation");
        page.Controls.Add(Text("With speakers, Claude can hear itself and stop in the middle of a sentence. This gives Claude a microphone without the sound of the speakers. You don't need it with headphones."));
        page.Controls.Add(_echo);
        page.Controls.Add(_echoText);
        page.Controls.Add(Row(_echoSetup));
        page.Controls.Add(Text(Cable.Credit));

        page.Controls.Add(_always);
        page.Controls.Add(Text("With echo cancellation, Claude's microphone stays on during a call, but it hears only what is meant for it: up to 8 seconds after its answer, or after one of the phrases. "
            + "Voices with a name above are told apart from others. If you hang up yourself, the call stays off."));

        Heading("Updates and logs");
        page.Controls.Add(_updateText);
        page.Controls.Add(Row(_install, _update, _logs));
        page.Controls.Add(Text("Sound is checked on this laptop and never saved or sent by this app. Unofficial; not made by Anthropic."));
        // On a small screen the page scrolls instead of running off it.
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        scroll.Controls.Add(page);
        Controls.Add(scroll);
        void Fit()
        {
            int most = Screen.FromControl(this).WorkingArea.Height - (Height - ClientSize.Height) - 20;
            bool scrolls = page.Height > most;
            ClientSize = new Size(page.Width + (scrolls ? SystemInformation.VerticalScrollBarWidth : 0), Math.Min(page.Height, most));
        }
        page.SizeChanged += (_, _) => Fit();
        Load += (_, _) => { Fit(); CenterToScreen(); };

        _toggle.Click += (_, _) => _listener.SetOn(!_listener.On);
        _test.Text = "Try it without speaking";
        _test.Click += async (_, _) =>
        {
            _test.Enabled = false;
            await Task.Run(() => _listener.OpenVoice());
            _test.Enabled = true;
        };
        _train.Click += (_, _) => { if (_listener.Training) _listener.CancelTraining(); else _listener.StartTraining(); };
        _forget.Text = "Forget my voice";
        _forget.Click += (_, _) => _listener.ForgetVoice();
        _otherCode.Text = "Use another device's code";
        _otherCode.Click += (_, _) => EnterCode();
        _compare.Click += (_, _) => { if (_listener.Calibration is { Done: false }) _listener.StopCalibration(); else _listener.Calibrate(); };
        _update.Text = "Check for updates";
        _update.Click += async (_, _) => await Check();
        _install.Text = "Update now";
        _install.Visible = false;
        _install.Click += async (_, _) => await Install(quit);
        _logs.Text = "Logs";
        LogWindow? logs = null;
        _logs.Click += (_, _) =>
        {
            if (logs == null)
            {
                logs = new LogWindow(icon);
                logs.FormClosed += (_, _) => logs = null;
                logs.Show(this);
            }
            logs.Activate();
        };
        _sensitivity.Value = Math.Clamp((int)Math.Round(100 * (Strict - _settings.Threshold) / (Strict - Eager)), 0, 100);
        _sensitivity.Scroll += (_, _) =>
        {
            float p = _sensitivity.Value / 100f;
            _settings.Threshold = Strict - p * (Strict - Eager);
            _settings.VoiceThreshold = VoiceStrict - p * (VoiceStrict - VoiceEager);
            _listener.ApplySettings();
            _settings.Save();
        };
        _always.Checked = _settings.AlwaysOn;
        _always.CheckedChanged += (_, _) => { _settings.AlwaysOn = _always.Checked; _settings.Save(); };
        _learn.Checked = _settings.LearnVoices;
        _learn.CheckedChanged += (_, _) => { _settings.LearnVoices = _learn.Checked; _settings.Save(); _listener.ApplySettings(); RefreshState(); };
        _only.Checked = _settings.OnlyKnown;
        _only.CheckedChanged += (_, _) => { _settings.OnlyKnown = _only.Checked; _settings.Save(); };
        _startup.Checked = Store.StartsWithWindows;
        _startup.CheckedChanged += (_, _) => Store.StartsWithWindows = _startup.Checked;
        _turns.Checked = _settings.TakeTurns;
        _turns.CheckedChanged += (_, _) => { _settings.TakeTurns = _turns.Checked; _settings.Save(); };
        void ShowSilence() => _silenceText.Text = $"Claude's microphone stays on for {_settings.Silence} seconds of silence after Claude's answer. As long as it's on, other sound stays at 15%. Say “Hey Claude” to go on after that.";
        _silence.Value = Math.Clamp(_settings.Silence, _silence.Minimum, _silence.Maximum);
        _silence.Enabled = _settings.TakeTurns;
        _turns.CheckedChanged += (_, _) => _silence.Enabled = _turns.Checked;
        _silence.ValueChanged += (_, _) => { _settings.Silence = _silence.Value; _settings.Save(); ShowSilence(); };
        ShowSilence();
        _echoSetup.Text = "Set up echo cancellation";
        _echoSetup.Click += async (_, _) => await SetUpEcho();
        _echo.Checked = _settings.CancelEcho;
        _echo.CheckedChanged += (_, _) => { _settings.CancelEcho = _echo.Checked; _settings.Save(); };
        ShowEcho();
        _link.Checked = _settings.LinkOn;
        _link.CheckedChanged += (_, _) =>
        {
            _settings.LinkOn = _link.Checked;
            if (_settings.LinkCode.Length != 8) _settings.LinkCode = LinkCodec.NewCode();
            _settings.Save();
            _listener.UpdateLink();
            RefreshState();
        };
        _timer.Tick += (_, _) => _level.Value = Math.Clamp((int)(_listener.Closeness * 100), 0, 100);
        VisibleChanged += (_, _) => { _timer.Enabled = Visible; if (Visible) RefreshState(); };
        RefreshState();
    }

    Updater.Build? _newer;

    async Task Check()
    {
        _update.Enabled = _install.Visible = false;
        _updateText.Text = "Looking for a newer version…";
        try
        {
            _newer = await Task.Run(Updater.Check);
            _updateText.Text = _newer == null
                ? $"Version {Updater.Current} is the newest."
                : $"Version {_newer.Number} is available. You have version {Updater.Current}."
                    + (_newer.News.Length == 0 ? "" : "\n\nWhat's new:\n" + string.Join("\n", _newer.News.Select(n => "• " + n)));
            _install.Visible = _newer != null;
        }
        catch (Exception e)
        {
            Store.Log("Update: " + e.Message);
            _updateText.Text = "Looking for a newer version didn't work. " + e.Message;
        }
        _update.Enabled = true;
    }

    async Task Install(Action quit)
    {
        if (_newer is not Updater.Build newer) return;
        _update.Enabled = _install.Enabled = false;
        try
        {
            var progress = new Progress<int>(p => _updateText.Text = $"Downloading version {newer.Number}: {p}%");
            string file = await Task.Run(() => Updater.Download(newer, ((IProgress<int>)progress).Report));
            Updater.Start(file);
            quit();
            return;
        }
        catch (Exception e)
        {
            Store.Log("Update: " + e.Message);
            _updateText.Text = "The update didn't work. " + e.Message;
        }
        _update.Enabled = _install.Enabled = true;
    }

    void ShowEcho()
    {
        bool there;
        try { there = Cable.Installed; }
        catch (Exception e) { Store.Log("Sound devices: " + e.Message); there = false; }
        _echo.Visible = there;
        _echoSetup.Visible = !there;
        _echoText.Text = there ? "Keep Hey Claude running while you talk to Claude. Quitting it gives Claude the usual microphone again."
            : "Windows asks for permission once, for the driver.";
    }

    async Task SetUpEcho()
    {
        _echoSetup.Enabled = false;
        _echoText.Text = "Setting up…";
        string? problem = null;
        try
        {
            if (await Task.Run(Cable.Install)) _echo.Checked = true;
            else problem = "The driver is there after the next restart of Windows. Turn this on then.";
        }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223) { problem = "Not set up, because Windows wasn't given permission."; }
        catch (Exception e)
        {
            Store.Log("Echo setup: " + e);
            problem = "That didn't work. " + e.Message;
        }
        ShowEcho();
        if (problem != null) _echoText.Text = problem;
        _echoSetup.Enabled = true;
    }

    /// <summary>Joins the devices that already share a code.</summary>
    void EnterCode()
    {
        using var ask = new Form
        {
            Text = "Hey Claude Beta", Font = Font, AutoScaleMode = AutoScaleMode.Dpi, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, StartPosition = FormStartPosition.CenterParent, Padding = new Padding(12),
        };
        var code = new TextBox { Width = 160, Font = new Font("Segoe UI Semibold", 14f) };
        var ok = MakeButton();
        ok.Text = "Use this code";
        ok.Enabled = false;
        ok.DialogResult = DialogResult.OK;
        string Digits() => string.Concat(code.Text.Where(char.IsAsciiDigit));
        code.TextChanged += (_, _) => ok.Enabled = Digits().Length == 8;
        var page = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown };
        page.Controls.AddRange(new Control[] { Text("Type the 8-digit code that your other device shows."), code, ok });
        ask.Controls.Add(page);
        ask.AcceptButton = ok;
        if (ask.ShowDialog(this) != DialogResult.OK) return;
        _settings.LinkCode = Digits();
        _settings.Save();
        _listener.UpdateLink();
        RefreshState();
    }

    static Control Row(params Control[] items)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 4, 0, 0) };
        row.Controls.AddRange(items);
        return row;
    }

    /// <summary>One line for every voice. Rebuilt only when something has changed, so that typing isn't interrupted.</summary>
    void ShowPeople()
    {
        var all = _listener.People.All;
        string now = string.Join("|", all.Select(p => $"{p.Id} {p.Name} {p.Allowed}"));
        _only.Visible = all.Any(p => p.Name != "");
        if (now == _shown || _people.ContainsFocus && _people.Controls.OfType<TextBox>().Any(b => b.Focused)) return;
        _shown = now;
        _people.SuspendLayout();
        foreach (Control old in _people.Controls.Cast<Control>().ToArray()) old.Dispose();
        _people.Controls.Clear();
        foreach (Person p in all)
        {
            var name = new TextBox { Width = 120, Text = p.Name, PlaceholderText = p.Label };
            void Rename() { if (name.Text.Trim() != p.Name) _listener.People.Change(p.Id, x => x.Name = name.Text.Trim()); }
            name.Leave += (_, _) => Rename();
            name.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; _level.Focus(); Rename(); RefreshState(); } };
            var allowed = new CheckBox { AutoSize = true, Text = "Allowed", Checked = p.Allowed };
            allowed.CheckedChanged += (_, _) => _listener.People.Change(p.Id, x => x.Allowed = allowed.Checked);
            var same = MakeButton();
            same.Text = "Same as…";
            same.Visible = all.Count > 1;
            same.Click += (_, _) =>
            {
                var menu = new ContextMenuStrip();
                foreach (Person other in all.Where(o => o.Id != p.Id)) menu.Items.Add(other.Label, null, (_, _) => _listener.People.Merge(other.Id, p.Id));
                menu.Show(same, 0, same.Height);
            };
            var forget = MakeButton();
            forget.Text = "Delete";
            forget.Click += (_, _) => _listener.People.Forget(p.Id);
            _people.Controls.AddRange(new Control[] { name, allowed, same, forget });
        }
        _people.ResumeLayout();
    }

    public void RefreshState()
    {
        ShowPeople();
        _status.Text = _listener.Status;
        _hint.Text = _listener.On
            ? (_listener.LastVoice == "" ? "" : $"Last “Hey Claude” by {_listener.LastVoice}. ") + "Closing this window keeps it running. You'll find it near the clock."
            : "Nothing is being listened to.";
        _toggle.Text = _listener.On ? "Turn off" : "Turn on";
        bool training = _listener.Training;
        _train.Text = training ? "Cancel" : _listener.Trained ? "Train again" : "Train my voice";
        _forget.Visible = _listener.Trained && !training;
        _test.Enabled = !training;
        _linkCode.Visible = _linkState.Visible = _compareText.Visible = _linkButtons.Visible = _settings.LinkOn;
        if (_settings.LinkOn)
        {
            _linkCode.Text = _settings.LinkCode.Length == 8 ? _settings.LinkCode[..4] + " " + _settings.LinkCode[4..] : "";
            var peers = _listener.Peers;
            _linkState.Text = peers.Count > 0 ? $"Connected to {string.Join(", ", peers)}."
                : "Type this code on your other devices. They need to be on the same Wi-Fi, listening, with the same option on and the newest version of Hey Claude. "
                  + "If Windows asks about network access, allow it for private networks.";
            PeerLink.CalibrationState? c = _listener.Calibration;
            bool comparing = c is { Done: false };
            _compare.Text = comparing ? "Cancel" : "Compare the microphones";
            _compare.Enabled = comparing || peers.Count > 0;
            _compareText.Text = c == null ? "Microphones hear differently, so do this once, and again when you add a device. Put all devices side by side, then press the button on one of them."
                : c.Done ? "Done. From now on the closest device answers."
                : $"With all devices side by side, say “Hey Claude” {Calibration.Times} times, a few seconds apart. Heard: {c.Count} of {Calibration.Times}"
                  + (c.Missing.Count > 0 ? $"\nThat one didn't count, because it didn't reach {string.Join(", ", c.Missing)}. Say it again." : "");
        }
        _trainText.Text = training
            ? $"Wait a second, then say “Hey Claude” {Listener.Takes} times, with a short pause after each.\n"
              + $"Heard: {_listener.TakesDone} of {Listener.Takes}"
              + (_listener.LastTakeRejected ? "\nThat one didn't sound right. Say it again on its own." : "")
            : _listener.Trained ? "Trained on your voice."
            : "Train it once so it catches your “Hey Claude” more reliably. It takes about 30 seconds.";
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            _listener.CancelTraining();
            Hide();
        }
        base.OnFormClosing(e);
    }
}
