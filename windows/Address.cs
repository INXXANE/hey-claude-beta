using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace HeyClaude;

/// <summary>Whether somebody talks to Claude or about it, from the words around the name. A guess, for English.</summary>
static class Address
{
    static readonly string[] Greetings = { "hey", "hay", "hi", "hello", "yo", "okay", "ok", "so", "um", "uh", "oh", "well", "and", "now", "please", "a", "eh", "alright", "right" };
    /// <summary>How the recognizer writes the name.</summary>
    static readonly string[] Names = { "claude", "claud", "clod", "cloud", "clawed", "clawd", "claude's", "clot", "claw", "aclod", "clud" };
    /// <summary>After a name, these tell something about its owner.</summary>
    static readonly string[] Tells = { "said", "says", "told", "tells", "thinks", "thought", "made", "makes", "gave", "gives", "wrote", "writes", "helped", "helps", "works", "worked", "knows", "just", "actually", "seems", "keeps", "always", "never", "code", "ai", "isn't", "wasn't", "doesn't", "didn't", "couldn't", "won't" };
    /// <summary>These can also begin a question.</summary>
    static readonly string[] Either = { "is", "was", "has", "had", "does", "did", "will", "would", "can", "could", "might", "should", "can't" };
    /// <summary>They do if one of these comes next: "Claude, is it raining?"</summary>
    static readonly string[] Asks = { "you", "it", "there", "that", "this", "these", "those", "the", "my", "he", "she", "they", "we", "i", "your", "a", "an", "anyone", "someone", "tell" };

    /// <summary>Other words that sound like the name, when the recognizer is sure of them.</summary>
    static readonly string[] Others = { "flawed", "clause", "clyde", "claudia", "clock", "cloudy", "blood", "class" };
    /// <summary>What comes before the name when it is talked about.</summary>
    static readonly string[] About = { "asked", "ask", "told", "tell", "use", "used", "using", "with", "about", "like", "maybe", "that", "is", "was", "by", "from", "to", "of" };
    /// <summary>All the ways in which the recognizer wrote "Claude" after a greeting in tests: clod, cloud, lod, claw, clout, cloth...</summary>
    static readonly Regex Like = new("^.{0,2}l(o|a|au|aw|ou|or|oa)[rw]?(d|de|t|g|th|ed)?$");

    /// <param name="greeted">Whether "Hey", "Yo" or "Okay" was heard clearly before the name. Then it is only checked that the name was one.</param>
    /// <param name="heard">From the last pause before the name until some words after it.</param>
    public static bool ToClaude(string heard, bool greeted = false)
    {
        string[] words = heard.ToLowerInvariant().Replace('’', '\'').Split(new[] { ' ', ',', '.', '!', '?', ';', ':', '-', '"' }, StringSplitOptions.RemoveEmptyEntries);
        if (greeted && words.Length > 0)
        {
            int at = Array.FindIndex(words, w => Names.Contains(w) || Like.IsMatch(w) && !Others.Contains(w));
            return at is >= 0 and <= 3 && (at == 0 || !About.Contains(words[at - 1]));
        }
        int start = 0;
        while (start < words.Length - 1 && Greetings.Contains(words[start])) start++;
        int name = Array.FindIndex(words, w => Names.Contains(w));
        // "I asked Claude about it."
        if (name > start) return false;
        if (Others.Contains(words.ElementAtOrDefault(start))) return false;
        // Without a sentence around it the name is often written as another word, but it is the first one.
        string[] after = words.Skip(start + 1).ToArray();
        if (after.Length > 0 && Tells.Contains(after[0])) return false;
        if (after.Length > 0 && Either.Contains(after[0])) return after.Length > 1 && Asks.Contains(after[1]);
        return !(name >= 0 && words[name].EndsWith("'s"));
    }

    /// <summary>Run by the build. Returns what is wrong, or null.</summary>
    public static string? Test()
    {
        foreach (var (heard, to) in new[]
        {
            ("Claude.", true), ("Yo, Claude!", true), ("Lord,", true), ("", true), ("Claude, what's the weather tomorrow?", true), ("Lot, what's the weather tomorrow?", true),
            ("Claude, can you set a timer?", true), ("Claude, is it raining?", true), ("Hey Claude, tell me a joke", true), ("Okay Claude, listen.", true), ("Claude, could you help", true),
            ("I asked Claude about it yesterday.", false), ("Claude is really good at coding.", false), ("Lot is really good at coding.", false), ("The cloud is getting darker.", false),
            ("Claude can't do that", false), ("Claude said it's fine", false), ("My files are in the cloud", false), ("Claude's answer was wrong", false), ("Lord said it is fine.", false),
        })
            if (ToClaude(heard) != to) return $"\"{heard}\" is taken for talking {(to ? "about" : "to")} Claude";
        // As the recognizer wrote real recordings and computer voices.
        foreach (var (heard, to) in new[]
        {
            ("Okay, Claude, set a timer.", true), ("Kit Cloud said a timer.", true), ("The key claw at set of timer", true), ("A clawed, tell me a joke.", true), ("Look a-clod, said the timer.", true), ("", true),
            ("Heels and claws lay eggs.", false), ("His long jaws were stint.", false), ("Hey, Clyde, how are you?", false), ("I told Claude about it", false),
        })
            if (ToClaude(heard, true) != to) return $"\"{heard}\" after a greeting is taken for {(to ? "something else" : "Claude")}";
        return null;
    }
}
