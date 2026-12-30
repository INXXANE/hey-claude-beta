using System;
using System.Collections.Generic;

namespace HeyClaude;

/// <summary>
/// Brings the two sounds together, which arrive on different threads and with an unknown shift, and takes
/// one out of the other. 16 kHz mono. The same as MusicRemover in the phone app.
/// </summary>
sealed class EchoRemover(Action<string> log)
{
    /// <summary>Head: the filter begins this much before the echo, so that small changes don't matter.</summary>
    public const int Head = 512;
    const int Look = 8_000, Same = 300, Near = 24, LongestWait = 12_800, Loud = 100, Latest = 12_800, Settle = 24_000, Unsure = 10 * 16_000;

    readonly object _lock = new();
    readonly Ring _speaker = new(), _mic = new();
    readonly EchoDelay _delay = new();
    readonly Clocks _clocks = new();
    EchoTracker _tracker = new();
    EchoCanceller _canceller = new();
    readonly short[] _micPart = new short[EchoCanceller.Block], _speakerPart = new short[EchoCanceller.Block];
    readonly EchoGate _gate = new();
    readonly EchoBands _bands = new();
    readonly short[] _bandPart = new short[EchoCanceller.Block];
    long _banded;
    long _offset, _done, _nextLook = Look, _loudUntil = long.MinValue, _foundAt, _held, _nextReport = 160_000;
    bool _began;
    int _moves;

    /// <summary>Tries another place for the echo at the same time, and takes over once it takes out clearly more.</summary>
    sealed class Rival(EchoCanceller canceller, double shift)
    {
        public readonly EchoCanceller Canceller = canceller;
        public readonly double Shift = shift;
        public double Left, Other;
        public int Blocks;
    }

    /// <summary>In blocks with sound: when a rival can win at the earliest, and when it is given up.</summary>
    const int Soonest = 16, Tries = 125;
    const double Clearer = 0.6;
    readonly short[] _nothing = new short[EchoCanceller.Block];
    Rival? _rival;
    double? _refused;
    long _refusedAt;

    // How well it works lately, to begin again if it doesn't at all.
    const int Patience = 190, MostPatience = 1_500;
    const double Useless = 0.7;
    int _failed, _tried, _patience = Patience;

    // In a pause nothing can be measured, so there the usual difference of the clocks counts, not the last guess.
    const int Pause = 12;
    double _steady;
    int _quiet;

    // After a pause, until the filter has proved that it still works.
    const int Long = 60, Early = 25, Far = 9_600;
    int _early;
    // The part of the time lately in which only a louder voice came through. More than that would lock the user out.
    const double Most = 0.2;
    double _strict;
    bool _knows;
    double _earlyHeard, _earlyLeft;
    readonly SoundFit _fit = new();
    readonly Arrival _micCame = new(), _speakerCame = new();
    double _before, _after, _samples, _cut;
    /// <summary>How much of the microphone's sound is louder than it can hear, which nothing can take out. 0 to 1.</summary>
    double Cut => _samples > 0 ? _cut / _samples : 0;
    double? _other;

    public bool Found { get; private set; }

    /// <summary>By how many dB the sound of the speakers got less in the last seconds.</summary>
    public double Less => _leftLong > 0 ? 10 * Math.Log10(_heardLong / _leftLong) : 0;
    double _heardLong, _leftLong;

    /// <summary>What the speakers play.</summary>
    public void Played(ReadOnlySpan<short> sound)
    {
        lock (_lock)
        {
            _speaker.Add(sound);
            for (; _speaker.End - _banded >= EchoCanceller.Block; _banded += EchoCanceller.Block)
            {
                _speaker.Copy(_banded, _bandPart);
                _bands.Played(_bandPart);
            }
            _speakerCame.Add(sound.Length);
        }
    }

    /// <summary>What the microphone hears. Returns what is ready, always whole blocks.</summary>
    /// <param name="strict">Gets the same for Claude: rather silence than an echo that it could take for the user.</param>
    public short[] Heard(ReadOnlySpan<short> sound, List<short>? strict = null)
    {
        lock (_lock)
        {
            if (!_began && _speaker.End > 0)
            {
                _began = true;
                _offset = _speaker.End - _mic.End - sound.Length;
            }
            _mic.Add(sound);
            _micCame.Add(sound.Length);
            if (_began && _mic.End >= _nextLook) LookForShift();
            var ready = new List<short>();
            var clean = new short[EchoCanceller.Block];
            while (_mic.End - _done >= EchoCanceller.Block && Remove(clean))
            {
                ready.AddRange(clean);
                if (strict != null)
                {
                    Restrain(clean);
                    strict.AddRange(clean);
                }
                _done += EchoCanceller.Block;
            }
            return ready.ToArray();
        }
    }

    /// <summary>False to wait for the speakers' sound.</summary>
    bool Remove(short[] clean)
    {
        _mic.Copy(_done, _micPart);
        if (!Found)
        {
            _micPart.CopyTo(clean, 0);
            return true;
        }
        double from = _done + _offset - _clocks.Shift(_done) + Head;
        if (from + clean.Length + 3 > _speaker.End)
        {
            if (_mic.End - _done <= LongestWait) return false;
            _micPart.CopyTo(clean, 0);
            return true;
        }
        _speaker.Copy(from, 1 - _clocks.Rate, _speakerPart);
        _canceller.Process(_micPart, _speakerPart, clean);
        _fit.Add(_micPart, _speakerPart);
        if (_tracker.Hear(_micPart, _canceller.Expected) is float later) Track(later);
        Compete();
        Rest();
        for (int i = 0; i < clean.Length; i++)
        {
            _before += (double)_micPart[i] * _micPart[i];
            _samples++;
            if (Math.Abs((int)_micPart[i]) >= 32_000) _cut++;
            _after += (double)clean[i] * clean[i];
        }
        if (_canceller.Played > 1e-4f)
        {
            _heardLong += 0.004 * (_canceller.Left + _canceller.Removed - _heardLong);
            _leftLong += 0.004 * (_canceller.Left - _leftLong);
        }
        if (_done >= _nextReport)
        {
            if (_before > 0 && _after > 0)
                log(FormattableString.Invariant($"The speakers' sound is {10 * Math.Log10(_before / _after):F0} dB less, their clock {_clocks.Rate * 1e6:F0} millionths off, moved {_moves} times, microphone at {10 * Math.Log10(_before / Math.Max(1, _samples)):F0} dB, {Cut:P2} cut off; {Fit()}"));
            _before = _after = _samples = _cut = 0;
            _nextReport = Math.Min(_done * 2, _done + 2 * 960_000);
        }
        return true;
    }

    void Compete()
    {
        if (_rival is not Rival rival) return;
        double from = _done + _offset - rival.Shift - _clocks.Rate * (_done - _refusedAt) + Head;
        if (from + EchoCanceller.Block + 3 > _speaker.End) { _rival = null; return; }
        _speaker.Copy(from, 1 - _clocks.Rate, _speakerPart);
        rival.Canceller.Process(_micPart, _speakerPart, _nothing);
        if (rival.Canceller.Played < 1e-4f && _canceller.Played < 1e-4f) return;
        // Its first blocks are missing the echo of what came before.
        if (++rival.Blocks <= 12) return;
        rival.Left += rival.Canceller.Left;
        rival.Other += Math.Min(_canceller.Left, _canceller.Left + _canceller.Removed);
        if (rival.Blocks >= 12 + Soonest && rival.Left < Clearer * rival.Other)
        {
            _canceller = rival.Canceller;
            _clocks.Correct(_done, rival.Shift + _clocks.Rate * (_done - _refusedAt) - _clocks.Shift(_done), 0);
            _tracker = new EchoTracker();
            _rival = null;
            _refused = null;
            _failed = _tried = 0;
            Moved();
            _gate.Fits();
        }
        else if (rival.Blocks > Tries || rival.Blocks >= 12 + 2 * Soonest && rival.Left > rival.Other)
        {
            _rival = null;
            _refused = rival.Shift;
        }
    }

    void Rest()
    {
        if (_canceller.Played < 1e-5f)
        {
            if (++_quiet == Pause) _clocks.Set(_done, _steady);
            return;
        }
        if (_quiet > Long) { _early = 5 * Early; _earlyHeard = _earlyLeft = 0; }
        _quiet = 0;
        if (_canceller.Played < 1e-4f) return;
        if (_early > 0)
        {
            _early--;
            _earlyHeard += _canceller.Left + _canceller.Removed;
            _earlyLeft += _canceller.Left;
            if (_early % Early == 0)
            {
                if (_earlyLeft < 0.4 * _earlyHeard) _early = 0;
                _earlyHeard = _earlyLeft = 0;
            }
        }
        _steady += 0.001 * (_clocks.Rate - _steady);
        if (_canceller.Left > Useless * (_canceller.Left + _canceller.Removed)) _failed++;
        if (++_tried < _patience) return;
        // Not all of it, because the user's own words can't be taken out either.
        bool useless = _failed > 0.8 * _tried;
        _failed = _tried = 0;
        if (!useless) { _patience = Patience; return; }
        _patience = Math.Min(_patience * 2, MostPatience);
        // Music repeats itself, so the first place found can be a beat too early or too late.
        Found = false;
        _rival = null;
        _refused = _other = null;
        _delay.Reset();
        _nextLook = _mic.End;
    }

    void Track(float later)
    {
        bool jump = Math.Abs(later) > 8;
        double by = jump ? later : 0.4 * later;
        if (jump)
        {
            _canceller.Restore();
            Moved();
        }
        _clocks.Correct(_done + EchoCanceller.Block, by, jump ? 0 : 5e-5 * later);
        _tracker.Moved((float)by);
    }

    void Moved()
    {
        _moves++;
        _gate.Close();
    }

    /// <summary>What could have been taken out, and whether both sounds came steadily.</summary>
    public string Fit() => $"{_fit.Take() ?? "too little to compare"}; microphone {_micCame.Take()}, speakers {_speakerCame.Take()}";

    /// <summary>How loud the speakers were at most around the place where the echo should be, or only after it.</summary>
    float Around(bool after = false)
    {
        long middle = _done + _offset - (long)_clocks.Shift(_done);
        float most = 0;
        for (long at = middle - (after ? 0 : Far); at < Math.Min(middle + Far, _speaker.End - EchoCanceller.Block); at += EchoCanceller.Block)
        {
            _speaker.Copy(at, _nothing);
            float sum = 0;
            foreach (short x in _nothing) sum += x / 32768f * (x / 32768f);
            most = MathF.Max(most, sum);
        }
        return most;
    }

    /// <summary>Whether the user speaks, by the pitches that the speakers leave free. While the filter works, it hears the user better.</summary>
    bool Voice()
    {
        long middle = _done + _offset - (long)_clocks.Shift(_done);
        // Where the echo is isn't always known exactly, and it can have moved just now.
        int around = Found && !_gate.Unsure ? Close : Far;
        return _bands.Voice(_micPart, (middle - around) / EchoCanceller.Block, middle / EchoCanceller.Block, (middle + Math.Min(around, Far)) / EchoCanceller.Block) && (!Found || _gate.Weak);
    }
    const int Close = 3_200;

    void Restrain(short[] clean)
    {
        _gate.Unsure = _strict < Most && (_early > 0 || _rival is Rival now && now.Blocks > 12 && now.Left < now.Other);
        if (_canceller.Played > 1e-4f) _strict += 0.001 * ((_gate.Unsure ? 1 : 0) - _strict);
        if (!Found && _knows)
        {
            // Looks for the place again. It is known how loud the echo gets, so the user, who is louder, still comes through.
            float heard = 0;
            foreach (short x in clean) heard += x / 32768f * (x / 32768f);
            _gate.Unsure = true;
            _gate.Voice = Voice();
            _gate.Pass(clean, heard, 0, heard, Around());
            return;
        }
        if (Found)
        {
            float played = _canceller.Played;
            if (_quiet <= Long) { if (_gate.Unsure) played = MathF.Max(played, Around()); }
            else if (Around(true) is var soon and > 1e-4f)
            {
                // The speakers have begun again, but by the usual delay their echo isn't due yet. After a pause it can
                // come sooner, above all with Bluetooth, and then those first words would pass for the user's.
                _gate.Unsure = true;
                played = MathF.Max(played, soon);
            }
            _gate.Voice = Voice();
            _gate.Pass(clean, _canceller.Left + _canceller.Removed, _canceller.Echo, _canceller.Left, played);
        }
        // Until it is known how the echo sounds, silence while something plays and as long after it as an echo can take.
        _speaker.Copy(_done + _offset, _speakerPart);
        if (Array.Exists(_speakerPart, s => Math.Abs((int)s) > Loud)) _loudUntil = _done + Latest;
        _knows |= Found && _done > _foundAt + Settle;
        if (_done >= _loudUntil || Silent || _knows) return;
        Array.Clear(clean);
        if (Found || (_held += clean.Length) < Unsure) return;
        Silent = true;
        log("No echo found, as with headphones");
    }

    /// <summary>Nothing of the speakers' sound reaches the microphone, as with headphones.</summary>
    public bool Silent { get; set; }

    void LookForShift()
    {
        const int size = EchoDelay.Size / 2;
        // Often while the filter takes nothing out, so that the user can be told from the echo again soon.
        _nextLook = _mic.End + (!Found ? Look : _gate.Lost ? Look / 2 : Look * 2);
        // The newest part of which both are there.
        long first = Math.Min(_mic.End, _speaker.End - _offset) - size;
        if (first < 0) return;
        short[] mic = new short[size], speaker = new short[size];
        _mic.Copy(first, mic);
        _speaker.Copy(first + _offset, speaker);
        if (_delay.Find(mic, speaker) is not double found) return;
        if (Found) Follow(found, first + size / 2);
        else Begin(found);
    }

    void Begin(double found)
    {
        // A single answer can be a repeating beat.
        double? before = _other;
        _other = found;
        if (before == null || Math.Abs(found - before.Value) > Same) return;
        _other = null;
        Found = true;
        Silent = false;
        _foundAt = _mic.End;
        _clocks.Start(_mic.End, found);
        if (_knows) _early = 5 * Early;
        _rival = null;
        _refused = null;
        _canceller = new EchoCanceller();
        _tracker = new EchoTracker();
        log($"Echo found, {found / 16:F0} ms apart");
    }

    /// <summary>
    /// Looks all the time where the echo is, also while everything seems fine: the delay of a Bluetooth speaker
    /// can change while nothing plays, and by more than the tracker can see.
    /// </summary>
    void Follow(double found, long middle)
    {
        double? before = _other;
        _other = found;
        if (_rival != null || Math.Abs(found - _clocks.Shift(middle)) < Near) return;
        if (before == null || Math.Abs(found - before.Value) > Near) return;
        if (_refused is double no && Math.Abs(found - no) < Near && _done - _refusedAt < 160_000) return;
        // The room is still the same, so what the filter knows is right at the new place too.
        _refusedAt = _done;
        _rival = new Rival(_canceller.Twin(), found);
    }

    /// <summary>
    /// The microphone and the speakers can run on different clocks, which differ by some millionths, above all
    /// with Bluetooth. That moves the echo all the time, and a filter that has to follow that never becomes exact.
    /// </summary>
    sealed class Clocks
    {
        const double Fastest = 0.001;
        double _base;
        long _at;

        /// <summary>Samples that the shift grows by with every sample.</summary>
        public double Rate { get; private set; }

        public double Shift(long sample) => _base + Rate * (sample - _at);

        public void Correct(long sample, double by, double faster)
        {
            _base = Shift(sample) + by;
            _at = sample;
            Rate = Math.Clamp(Rate + faster, -Fastest, Fastest);
        }

        public void Set(long sample, double rate)
        {
            _base = Shift(sample);
            _at = sample;
            Rate = rate;
        }

        public void Start(long sample, double shift)
        {
            _base = shift;
            _at = sample;
            Rate = 0;
        }
    }

    /// <summary>The last seconds of a sound, by the number of the sample. Before and after them is silence.</summary>
    sealed class Ring
    {
        readonly short[] _data = new short[1 << 17];
        public long End { get; private set; }

        public void Add(ReadOnlySpan<short> sound)
        {
            for (int i = 0; i < sound.Length; i++) _data[(End + i) & (_data.Length - 1)] = sound[i];
            End += sound.Length;
        }

        short At(long at) => at < 0 || at >= End || at < End - _data.Length ? (short)0 : _data[at & (_data.Length - 1)];

        public void Copy(long from, short[] into)
        {
            for (int i = 0; i < into.Length; i++) into[i] = At(from + i);
        }

        /// <summary>Every <paramref name="step"/>th sample, also between two of them.</summary>
        public void Copy(double from, double step, short[] into)
        {
            for (int i = 0; i < into.Length; i++)
            {
                double exact = from + i * step;
                long at = (long)Math.Floor(exact);
                float t = (float)(exact - at), a = At(at - 1), b = At(at), c = At(at + 1), d = At(at + 2);
                // Hermite's cubic curve through the four around it.
                float y = b + 0.5f * t * (c - a + t * (2 * a - 5 * b + 4 * c - d + t * (3 * (b - c) + d - a)));
                into[i] = (short)Math.Clamp(y, -32768, 32767);
            }
        }
    }
}
