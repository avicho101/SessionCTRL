using System.Security.Cryptography;
using System.Text;

namespace SessionCTRL.Core.Security;

public sealed record PasswordGeneratorOptions
{
    public int Length { get; init; } = 20;
    public bool Upper { get; init; } = true;
    public bool Lower { get; init; } = true;
    public bool Digits { get; init; } = true;
    public bool Symbols { get; init; } = true;
    public bool ExcludeAmbiguous { get; init; } = true;
}

/// <summary>Cryptographically random strong password generator used by the credential editor.</summary>
public static class PasswordGenerator
{
    public const int MinLength = 8;
    public const int MaxLength = 128;

    private const string LowerChars = "abcdefghijklmnopqrstuvwxyz";
    private const string UpperChars = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    private const string DigitChars = "0123456789";
    private const string SymbolChars = "!@#$%^&*()-_=+[]{};:,.?/~";
    private const string AmbiguousChars = "Il1O0o";

    public static string Generate(PasswordGeneratorOptions? options = null)
    {
        options ??= new PasswordGeneratorOptions();
        var length = Math.Clamp(options.Length, MinLength, MaxLength);
        var lower = options.Lower ? Strip(LowerChars, options.ExcludeAmbiguous) : "";
        var upper = options.Upper ? Strip(UpperChars, options.ExcludeAmbiguous) : "";
        var digits = options.Digits ? Strip(DigitChars, options.ExcludeAmbiguous) : "";
        var symbols = options.Symbols ? SymbolChars : "";
        var pools = new[] { lower, upper, digits, symbols }.Where(p => p.Length > 0).ToList();
        if (pools.Count == 0) pools.Add(LowerChars + UpperChars + DigitChars);

        var all = string.Concat(pools);
        var chars = new List<char>(length);
        foreach (var pool in pools)
            if (chars.Count < length) chars.Add(pool[RandomNumberGenerator.GetInt32(pool.Length)]);
        while (chars.Count < length) chars.Add(all[RandomNumberGenerator.GetInt32(all.Length)]);

        // Fisher-Yates shuffle with a cryptographic RNG so required characters are not at fixed positions.
        for (var i = chars.Count - 1; i > 0; i--)
        {
            var j = RandomNumberGenerator.GetInt32(i + 1);
            (chars[i], chars[j]) = (chars[j], chars[i]);
        }
        return new string(chars.ToArray());
    }

    /// <summary>Rough entropy estimate in bits from the length and the character classes present.</summary>
    public static double EstimateEntropyBits(string? password)
    {
        if (string.IsNullOrEmpty(password)) return 0;
        var pool = 0;
        if (password.Any(char.IsLower)) pool += 26;
        if (password.Any(char.IsUpper)) pool += 26;
        if (password.Any(char.IsDigit)) pool += 10;
        if (password.Any(c => !char.IsLetterOrDigit(c))) pool += 33;
        if (pool == 0) pool = 1;
        return password.Length * Math.Log2(pool);
    }

    public static string StrengthLabel(string? password)
    {
        var bits = EstimateEntropyBits(password);
        return bits switch
        {
            < 40 => "Weak",
            < 60 => "Fair",
            < 85 => "Strong",
            _ => "Very strong",
        };
    }

    public static string Describe(string? password)
    {
        if (string.IsNullOrEmpty(password)) return "No password entered.";
        return $"{StrengthLabel(password)} — {EstimateEntropyBits(password):0} bits of entropy, {password.Length} characters.";
    }

    // ---------------------------------------------------------------- passphrases

    /// <summary>A compact built-in list of simple, easy-to-type words for passphrase generation.</summary>
    private static readonly string[] PassphraseWords =
    {
        "amber", "anchor", "apple", "arrow", "atlas", "aurora", "badger", "baker", "banjo", "beacon", "berry", "birch",
        "bison", "blossom", "breeze", "bronze", "bubble", "cabin", "cactus", "candle", "canyon", "cargo", "castle", "cedar",
        "cherry", "cinder", "cobalt", "comet", "copper", "coral", "cotton", "crane", "crater", "crimson", "crystal", "daisy",
        "dawn", "delta", "desert", "dolphin", "dragon", "eagle", "echo", "ember", "emerald", "falcon", "feather", "fern",
        "fiddle", "flint", "forest", "fossil", "frost", "garden", "gecko", "ginger", "glacier", "granite", "grape", "harbor",
        "hazel", "hickory", "honey", "horizon", "indigo", "island", "ivory", "jade", "jasmine", "jasper", "jungle", "kettle",
        "kiwi", "lagoon", "lantern", "lark", "lava", "leaf", "lemon", "lily", "linden", "lizard", "lobster", "lotus",
        "lunar", "lynx", "magnet", "mango", "maple", "marble", "meadow", "melon", "meteor", "mint", "mirror", "monsoon",
        "moon", "moss", "mountain", "nectar", "nebula", "nickel", "night", "noble", "north", "nutmeg", "oasis", "ocean",
        "olive", "onyx", "opal", "orange", "orchid", "otter", "owl", "oyster", "panda", "papaya", "peach", "pearl",
        "pebble", "pelican", "pepper", "petal", "phoenix", "pine", "planet", "plum", "polar", "pond", "poppy", "prism",
        "puffin", "pumpkin", "quartz", "quill", "rabbit", "radish", "rain", "raven", "reef", "ridge", "river", "robin",
        "rocket", "rosemary", "ruby", "saffron", "sage", "sailor", "salmon", "sand", "sapphire", "scarlet", "shadow", "shell",
        "shore", "sierra", "silver", "sky", "slate", "snow", "solar", "sparrow", "spice", "spring", "spruce", "star",
        "stone", "storm", "summer", "sunset", "swan", "tiger", "timber", "topaz", "tulip", "tundra", "turtle", "valley",
        "vanilla", "velvet", "violet", "walnut", "water", "willow", "wind", "winter", "wolf", "zephyr",
    };

    public const int MinPassphraseWords = 3;
    public const int MaxPassphraseWords = 12;
    public static int PassphraseVocabularySize => PassphraseWords.Length;

    /// <summary>Generates a Diceware-style passphrase from the built-in word list using a cryptographic RNG.</summary>
    public static string GeneratePassphrase(int words = 5, string separator = "-", bool capitalize = true, bool includeNumber = true)
    {
        words = Math.Clamp(words, MinPassphraseWords, MaxPassphraseWords);
        separator = string.IsNullOrEmpty(separator) ? "-" : separator;
        var parts = new List<string>(words + 1);
        for (var i = 0; i < words; i++)
        {
            var word = PassphraseWords[RandomNumberGenerator.GetInt32(PassphraseWords.Length)];
            if (capitalize) word = char.ToUpperInvariant(word[0]) + word[1..];
            parts.Add(word);
        }
        if (includeNumber) parts.Add(RandomNumberGenerator.GetInt32(10, 100).ToString());
        return string.Join(separator, parts);
    }

    public static double PassphraseEntropyBits(int words, bool includeNumber = true)
    {
        words = Math.Clamp(words, MinPassphraseWords, MaxPassphraseWords);
        return words * Math.Log2(PassphraseWords.Length) + (includeNumber ? Math.Log2(90) : 0);
    }

    private static string Strip(string chars, bool excludeAmbiguous)
    {
        if (!excludeAmbiguous) return chars;
        var sb = new StringBuilder(chars.Length);
        foreach (var c in chars)
            if (!AmbiguousChars.Contains(c)) sb.Append(c);
        return sb.ToString();
    }
}
