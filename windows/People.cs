using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace HeyClaude;

/// <summary>Somebody whose voice this laptop has heard. Only numbers, no sound, and they stay on this laptop.</summary>
sealed class Person
{
    public int Id { get; set; }
    /// <summary>Empty until somebody has given one.</summary>
    public string Name { get; set; } = "";
    /// <summary>May start Claude and talk to it.</summary>
    public bool Allowed { get; set; } = true;
    /// <summary>The average of what was heard, and of how many times.</summary>
    public float[] Voice { get; set; } = Array.Empty<float>();
    public int Times { get; set; }
    public DateTime Since { get; set; }
    public DateTime Last { get; set; }
    public string Label => Name != "" ? Name : $"Voice {Id}";
}

/// <summary>
/// The voices that this laptop can tell apart. New ones are only learned while the user has turned that on. One that
/// nobody has named is forgotten after a day.
/// </summary>
sealed class People
{
    /// <summary>
    /// From this on it is the same person, and below the other one somebody else. In between it isn't clear. In a test
    /// with 60 people and about 2 seconds of speech, 1 of 100 strangers got more than 0.3.
    /// </summary>
    public const float Same = 0.36f, Other = 0.22f;
    const int MostCounted = 40, MostUnnamed = 20;

    readonly object _lock = new();
    readonly List<Person> _all = new();
    readonly string? _path;

    public event Action? Changed;

    /// <param name="path">Null to keep nothing.</param>
    public People(string? path)
    {
        _path = path;
        try { if (path != null && File.Exists(path)) _all = JsonSerializer.Deserialize<List<Person>>(File.ReadAllText(path)) ?? new(); }
        catch (Exception e) { Store.Log("Voices not read: " + e.Message); }
    }

    public IReadOnlyList<Person> All { get { lock (_lock) return _all.OrderBy(p => p.Name == "").ThenBy(p => p.Id).ToList(); } }
    public bool AnyNamed { get { lock (_lock) return _all.Any(p => p.Name != ""); } }

    /// <summary>The one it is most like, and how much. Null if nobody is known yet.</summary>
    public (Person Person, float Alike)? Closest(float[] voice)
    {
        lock (_lock)
        {
            if (_all.Count == 0) return null;
            Person best = _all.MaxBy(p => SpeakerModel.Alike(SpeakerModel.Unit(p.Voice), voice))!;
            return (best, SpeakerModel.Alike(SpeakerModel.Unit(best.Voice), voice));
        }
    }

    /// <summary>After somebody has spoken long enough. Returns who it is, also somebody new, or null if that isn't clear.</summary>
    public Person? Heard(float[] voice, DateTime now, bool learn)
    {
        Person? who;
        bool news = false;
        lock (_lock)
        {
            var closest = Closest(voice);
            if (closest is { Alike: >= Same } known)
            {
                who = known.Person;
                who.Last = now;
                // Only what is surely that voice makes it better.
                if (known.Alike > Same + 0.1f)
                {
                    int count = Math.Min(who.Times, MostCounted);
                    who.Voice = who.Voice.Select((x, i) => (x * count + voice[i]) / (count + 1)).ToArray();
                    who.Times++;
                }
            }
            else
            {
                if (!learn || closest is { Alike: > Other }) return null;
                if (_all.Count(p => p.Name == "") >= MostUnnamed) _all.Remove(_all.Where(p => p.Name == "").MinBy(p => p.Last)!);
                who = new Person { Id = _all.Count == 0 ? 1 : _all.Max(p => p.Id) + 1, Voice = voice, Times = 1, Since = now, Last = now };
                _all.Add(who);
                news = true;
            }
            Save();
        }
        if (news) Changed?.Invoke();
        return who;
    }

    /// <summary>The one who has just trained the phrase. It is the user, unless that voice has a name already.</summary>
    public void Introduce(float[] voice, DateTime now) => Edit(all =>
    {
        Person? same = all.Where(p => SpeakerModel.Alike(SpeakerModel.Unit(p.Voice), voice) >= Same).MaxBy(p => SpeakerModel.Alike(SpeakerModel.Unit(p.Voice), voice));
        if (same == null) all.Add(same = new Person { Id = all.Count == 0 ? 1 : all.Max(p => p.Id) + 1, Voice = voice, Times = 1, Since = now, Last = now });
        if (same.Name == "") same.Name = "You";
    });

    /// <summary>Forgets those without a name that weren't given one within a day.</summary>
    public void Tidy(DateTime now)
    {
        lock (_lock)
        {
            if (_all.RemoveAll(p => p.Name == "" && now - p.Since > TimeSpan.FromDays(1)) == 0) return;
            Save();
        }
        Changed?.Invoke();
    }

    public void Change(int id, Action<Person> change) => Edit(p => { if (p.Find(x => x.Id == id) is Person one) change(one); });

    public void Forget(int id) => Edit(p => p.RemoveAll(x => x.Id == id));

    /// <summary>One person who got two.</summary>
    public void Merge(int into, int from) => Edit(p =>
    {
        if (into == from || p.Find(x => x.Id == into) is not Person a || p.Find(x => x.Id == from) is not Person b) return;
        a.Voice = a.Voice.Select((x, i) => (x * a.Times + b.Voice[i] * b.Times) / (a.Times + b.Times)).ToArray();
        a.Times += b.Times;
        if (a.Name == "") a.Name = b.Name;
        p.Remove(b);
    });

    void Edit(Action<List<Person>> edit)
    {
        lock (_lock)
        {
            edit(_all);
            Save();
        }
        Changed?.Invoke();
    }

    void Save()
    {
        try { if (_path != null) File.WriteAllText(_path, JsonSerializer.Serialize(_all)); }
        catch (Exception e) { Store.Log("Voices not saved: " + e.Message); }
    }
}
