using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace GarageGroup.Internal.Calendar.Mcp;

// Names in the directory are usually written in Latin letters, but in different ways: Yakovleva and Iakovleva,
// Yulia and Iuliia, Khabibullin and Habibullin. A name written in Cyrillic is searched in the common spellings
internal static class NameTransliteration
{
    // The spelling of passports and the spelling most people choose themselves
    private static readonly Dictionary<char, string[]> Letters = new()
    {
        ['а'] = ["a"], ['б'] = ["b"], ['в'] = ["v"], ['г'] = ["g"], ['д'] = ["d"],
        ['е'] = ["e"], ['ё'] = ["e", "yo"], ['ж'] = ["zh"], ['з'] = ["z"], ['и'] = ["i"],
        ['й'] = ["i", "y"], ['к'] = ["k"], ['л'] = ["l"], ['м'] = ["m"], ['н'] = ["n"],
        ['о'] = ["o"], ['п'] = ["p"], ['р'] = ["r"], ['с'] = ["s"], ['т'] = ["t"],
        ['у'] = ["u"], ['ф'] = ["f"], ['х'] = ["kh", "h"], ['ц'] = ["ts"], ['ч'] = ["ch"],
        ['ш'] = ["sh"], ['щ'] = ["shch", "sch"], ['ъ'] = ["ie", ""], ['ы'] = ["y"], ['ь'] = [""],
        ['э'] = ["e"], ['ю'] = ["iu", "yu"], ['я'] = ["ia", "ya"]
    };

    private const int MaxVariants = 4;

    internal static bool HasCyrillic(string text)
        =>
        text.Any(static letter => Letters.ContainsKey(char.ToLowerInvariant(letter)));

    // A few Latin spellings of the text: the first one uses the first spelling of every letter,
    // the others use the second spelling of the letters that have one
    internal static IReadOnlyList<string> GetVariants(string text)
    {
        var variants = new List<string> { Build(text, useSecond: false) };

        var second = Build(text, useSecond: true);
        if (variants.Contains(second, StringComparer.OrdinalIgnoreCase) is false)
        {
            variants.Add(second);
        }

        // 'Yakovleva' style: 'ya' and 'yu' at the start of a word, 'ia' and 'iu' elsewhere
        var mixed = BuildMixed(text);
        if (variants.Contains(mixed, StringComparer.OrdinalIgnoreCase) is false)
        {
            variants.Add(mixed);
        }

        return variants.Take(MaxVariants).ToArray();
    }

    private static string Build(string text, bool useSecond)
    {
        var builder = new StringBuilder(text.Length * 2);
        foreach (var letter in text)
        {
            builder.Append(Convert(letter, useSecond));
        }

        return builder.ToString();
    }

    private static string BuildMixed(string text)
    {
        var builder = new StringBuilder(text.Length * 2);
        for (var index = 0; index < text.Length; index++)
        {
            var lower = char.ToLowerInvariant(text[index]);
            var isWordStart = index is 0 || char.IsLetter(text[index - 1]) is false;

            // A vowel before 'я', 'ю' and 'е' makes them 'ya', 'yu' too: Mariya, Anastasiya
            var afterVowel = index > 0 && "аеёиоуыэюя".Contains(char.ToLowerInvariant(text[index - 1]));
            builder.Append(Convert(text[index], useSecond: (lower is 'я' or 'ю') && (isWordStart || afterVowel)));
        }

        return builder.ToString();
    }

    private static string Convert(char letter, bool useSecond)
    {
        var lower = char.ToLowerInvariant(letter);
        if (Letters.TryGetValue(lower, out var spellings) is false)
        {
            return letter.ToString();
        }

        var spelling = useSecond && spellings.Length > 1 ? spellings[1] : spellings[0];
        return char.IsUpper(letter) && spelling.Length > 0
            ? char.ToUpperInvariant(spelling[0]) + spelling[1..]
            : spelling;
    }
}
