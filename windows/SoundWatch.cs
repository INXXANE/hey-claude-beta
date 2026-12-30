using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace HeyClaude;

/// <summary>
/// Turns other sound down while the user and Claude talk. From "Hey Claude" it stays quiet until both have
/// been silent for a while; then Claude's microphone is turned off and the sound comes back. Outside of
/// that it is quiet whenever Claude speaks by itself, or the user speaks while Claude's microphone is on.
/// When Claude speaks by itself its microphone also comes on again, if it was this app that turned it off. Claude's
/// sound for that stays, because muting it would also mute what Claude says.
/// </summary>
sealed class SoundWatch : IDisposable
{
    int Pause => _settings.Silence * 1_000;
    /// <summary>Longer than the sound that Claude makes when the user hangs up.</summary>
    const int LongSound = 1_500;

    /// <summary>A pause this long means that Claude has said all, if nobody can answer any more.</summary>
    const int Finished = 1_000;

    readonly Settings _settings;
    readonly Thread _thread;
    Conversation? _next;
    volatile bool _stop;
    float _phrase = 62;

    /// <summary>This app has turned Claude's microphone off, not the user, who may want it to stay off.</summary>
    bool _mutedHere;

    /// <summary>The user has ended the last conversation by hand. Then nothing waits for more words.</summary>
    bool _byHand;
    /// <summary>Until then Claude's sound is the one for the button that the user has pressed.</summary>
    long _calm;

    readonly EchoGuard _echo;
    readonly MusicTap _music;

    public SoundWatch(Settings settings, EchoGuard echo, MusicTap music)
    {
        _music = music;
        _settings = settings;
        _echo = echo;
        _thread = new Thread(Run) { IsBackground = true, Name = "sound" };
        _thread.Start();
    }

    public void Begin(Conversation conversation) => Interlocked.Exchange(ref _next, conversation);

    void Run()
    {
        string? last = null;
        while (!_stop)
        {
            try
            {
                using var sound = new OtherSound();
                try
                {
                    // Volumes that couldn't be given back: this app was stopped in the middle, or the other one was closed.
                    sound.ReadClosed();
                    sound.Restore();
                    Watch(sound);
                }
                finally { sound.Restore(); }
            }
            catch (Exception e)
            {
                if (e.Message != last) Store.Log("Sound: " + e.Message);
                last = e.Message;
                Thread.Sleep(1_000);
            }
        }
    }

    void Watch(OtherSound sound)
    {
        // Claude can keep the microphone open after its button has turned it off.
        bool quiet = false, wasOpen = false, muted = false, repaired = false, other = false;
        long began = 0, spoke = 0, nextLook = 0, nextRepair = 0, micSeen = 0, nextButton = 0;
        int seenOn = 0;
        var claude = new Queue<bool>();
        Speech? user = null;
        try
        {
            while (!_stop)
            {
                Thread.Sleep(50);
                long now = Environment.TickCount64;
                void Converse(Conversation talk, bool byItself)
                {
                    user?.Dispose();
                    user = null;
                    // If Claude is still in the middle of a sentence, the sound waits for that.
                    quiet = !Talk(sound, talk, byItself);
                    spoke = Environment.TickCount64;
                    // Otherwise nobody would notice that the user speaks, if voice mode opened after all.
                    muted = talk.Open == true;
                    claude.Clear();
                    // What Claude said before that has nothing to do with the sound it makes now, for example for hanging up.
                    began = 0;
                    nextLook = 0;
                }
                if (Interlocked.Exchange(ref _next, null) is Conversation next)
                {
                    Converse(next, false);
                    continue;
                }
                if (!_settings.TakeTurns)
                {
                    user?.Dispose();
                    user = null;
                    if (quiet) sound.Restore();
                    quiet = false;
                    Thread.Sleep(500);
                    continue;
                }
                if (now >= nextLook)
                {
                    nextLook = now + (quiet ? 500 : 1_000);
                    if (quiet) sound.Lower(); else sound.FindClaude();
                    if (quiet)
                    {
                        // The user hangs up while Claude speaks by itself, for example.
                        ClaudeApp.Voice voice = ClaudeApp.VoiceNow();
                        if (voice == ClaudeApp.Voice.Closed && wasOpen)
                        {
                            Store.Log("Voice mode was closed by hand");
                            wasOpen = _mutedHere = quiet = false;
                            _calm = now + 3_000;
                            sound.Restore();
                        }
                        else if (voice != ClaudeApp.Voice.Unknown) wasOpen = voice != ClaudeApp.Voice.Closed;
                    }
                    else wasOpen = false;
                    bool listens = sound.ClaudeListens() != null;
                    if (!listens) muted = other = false;
                    // Also if its button is off, because the user can turn that on at any time. Without this Claude would hear silence.
                    else _echo.Need();
                    // Claude goes on recording with its microphone off, so only the button shows that it's on again.
                    // Without this look nothing would ever turn it off after that.
                    if (listens && muted && now >= nextButton)
                    {
                        seenOn = ClaudeApp.VoiceNow() == ClaudeApp.Voice.On ? seenOn + 1 : 0;
                        nextButton = now + 1_500;
                        if (seenOn >= 2) muted = false;
                    }
                    if (!muted) seenOn = 0;
                    if (listens && !muted)
                    {
                        micSeen = now;
                        _mutedHere = false;
                        if (!other)
                        {
                            // The user has turned it on by hand. Anything but voice mode, such as dictation, is left alone.
                            other = ClaudeApp.VoiceIsOpen() != true;
                            if (!other)
                            {
                                Store.Log("Claude's microphone was turned on by hand");
                                var talk = new Conversation(0);
                                talk.Started();
                                Converse(talk, false);
                                continue;
                            }
                        }
                        user ??= new Speech(_music, _phrase, 12);
                    }
                    else if (now - micSeen > 5_000)
                    {
                        user?.Dispose();
                        user = null;
                    }
                }
                if (!quiet && now >= nextRepair)
                {
                    nextRepair = now + 3_000;
                    // Only what an earlier run has left, not what is muted right now.
                    repaired = repaired || Hush.Repair(sound);
                    sound.Restore();
                }
                // A short sound isn't speech, only a notification.
                claude.Enqueue(sound.Claude() > Turns.ClaudeSpeaks);
                while (claude.Count > 10) claude.Dequeue();
                bool speaks = claude.Count(x => x) >= 5, userSpeaks = !speaks && user?.Speaking(now) == true;
                if (!claude.Contains(true)) began = 0;
                if (speaks && !quiet)
                {
                    if (began == 0)
                    {
                        // Claude also makes a sound when voice mode ends. That is no reason to turn the music down.
                        began = now;
                        bool? open = ClaudeApp.VoiceIsOpen();
                        if (open == false)
                        {
                            // It can still read something out.
                            began += 1_000;
                            _mutedHere = false;
                            Store.Log("Claude makes a sound, but its voice mode is closed");
                        }
                        if (open == true && now > _calm) began -= LongSound;
                    }
                    if (now - began < LongSound) continue;
                }
                if (speaks || userSpeaks)
                {
                    spoke = now;
                    if (!quiet)
                    {
                        _byHand = false;
                        Store.Log(speaks ? "Claude speaks by itself" : "The user speaks to Claude");
                        sound.Lower();
                        quiet = true;
                    }
                    if (!speaks || !_mutedHere) continue;
                    // So that the user can simply answer.
                    _mutedHere = false;
                    _echo.Need();
                    ClaudeApp.Outcome on = ClaudeApp.ListenAgain();
                    Store.Log("Microphone on again: " + on);
                    // Also if it was on already: this app has to turn it off again after that.
                    if (on is not (ClaudeApp.Outcome.Started or ClaudeApp.Outcome.AlreadyOn)) continue;
                    var talk = new Conversation(0);
                    talk.Started();
                    Converse(talk, true);
                }
                else if (quiet && now - spoke > (_byHand ? Finished : Pause))
                {
                    sound.Restore();
                    quiet = false;
                }
            }
        }
        finally { user?.Dispose(); }
    }

    /// <summary>A conversation from the phrase to its end. True if the sound is back already.</summary>
    /// <param name="byItself">Claude began it, not the user.</param>
    bool Talk(OtherSound sound, Conversation talk, bool byItself)
    {
        _mutedHere = _byHand = false;
        sound.Lower();
        while (talk.Open == null && !_stop) Thread.Sleep(50);
        if (talk.Open != true)
        {
            sound.Restore();
            return true;
        }
        if (talk.Phrase > 0) _phrase = talk.Phrase;
        using var user = new Speech(_music, _phrase, 15);
        var turns = new Turns(Environment.TickCount64, byItself);
        long micSeen = 0, nextLook = 0, nextNote = 0, nextButton = 0;
        bool wasOn = false, back = false;
        ClaudeApp.Voice seen = ClaudeApp.Voice.Unknown;
        // Whether Claude made a sound, in the last two seconds.
        var loud = new Queue<bool>();
        while (!_stop)
        {
            Thread.Sleep(50);
            long now = Environment.TickCount64;
            // The phrase again, in the middle of it: that only goes on.
            if (Interlocked.Exchange(ref _next, null) != null) turns = new Turns(now);
            if (now >= nextLook)
            {
                nextLook = now + 500;
                if (back) sound.FindClaude();
                else sound.Lower(); // also what has started playing since
                // Claude can let go of the microphone for a moment between two turns. On some laptops
                // Windows never says that it has it; then only the silence ends the conversation.
                string? where = sound.ClaudeListens();
                _echo.Need();
                if (where != null)
                {
                    if (micSeen == 0) Store.Log("Claude has the microphone, says " + where);
                    micSeen = now;
                }
                else if (micSeen != 0 && now - micSeen > 5_000)
                {
                    Store.Log("Conversation over: Claude's microphone is off");
                    sound.Restore();
                    return true;
                }
            }
            float claude = sound.Claude();
            loud.Enqueue(claude > Turns.ClaudeSpeaks);
            while (loud.Count > 40) loud.Dequeue();
            // The buttons say at once that the user has hung up or turned the microphone off. Twice the same, because they can change for a moment.
            if (now >= nextButton)
            {
                ClaudeApp.Voice before = seen;
                seen = ClaudeApp.VoiceNow();
                nextButton = Environment.TickCount64 + (seen is ClaudeApp.Voice.Muted or ClaudeApp.Voice.Closed ? 150 : 400);
                if (seen == ClaudeApp.Voice.On) wasOn = true;
                if (wasOn && seen == before && seen != ClaudeApp.Voice.On && seen != ClaudeApp.Voice.Unknown)
                {
                    _byHand = true;
                    _calm = now + 3_000;
                    // With its microphone off, Claude can go on speaking. What it plays for the button is short.
                    bool goesOn = seen == ClaudeApp.Voice.Muted && loud.Take(20).Count(x => x) >= 10 && loud.Skip(20).Count(x => x) >= 5;
                    Store.Log($"Conversation over: {(seen == ClaudeApp.Voice.Muted ? "the microphone was turned off" : "voice mode was closed")} by hand{(goesOn ? ", and Claude still speaks" : "")}");
                    if (!goesOn) sound.Restore();
                    return !goesOn;
                }
            }
            if (ClaudeApp.Testing && now >= nextNote)
            {
                nextNote = now + 1_000;
                Store.Log(FormattableString.Invariant($"user {user.Describe()}, Claude {claude:F4}"));
            }
            turns.Silence = Pause; // the user can move the slider meanwhile
            if (!turns.Over(now, user.Speaking(now), claude))
            {
                if (turns.Calm(now) == back) continue;
                back = !back;
                Store.Log(back ? "The sound comes back, and Claude goes on listening" : claude > Turns.ClaudeSpeaks ? "Claude goes on speaking" : "The user goes on speaking");
                // A singer must not pass for the user.
                user.Quieter = back ? 12 : 15;
                if (back) sound.Restore(); else sound.Lower();
                continue;
            }
            string why = $"{turns.Describe(now)}, user {user.Describe()}";
            // Together with the microphone, which takes a second to turn off.
            sound.Restore();
            bool off;
            // Short, because Claude may say something right after that.
            using (new Hush(400)) off = ClaudeApp.StopListening();
            // If Claude has only talked to itself, the next word must not start that again.
            _mutedHere = off && !turns.Alone;
            Store.Log($"Conversation over: {why}; microphone off: {off}");
            return true;
        }
        return true;
    }

    public void Dispose()
    {
        _stop = true;
        _thread.Join(3_000);
    }
}
