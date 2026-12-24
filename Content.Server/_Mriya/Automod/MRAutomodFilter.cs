using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Content.Server._Mriya.Automod;

/// <summary>
///     Compiled word filter of a single automod rule.
///     Tells apart a plainly written word from one that was disguised to get past the filter.
/// </summary>
public sealed class MRAutomodFilter
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string WordStart = @"(?<![\p{L}\p{N}])";
    private const string WordEnd = @"(?![\p{L}\p{N}])";

    // Shorter words are too easy to hit by accident once separators and lookalikes are allowed.
    private const int MinBypassLetters = 3;

    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(100);

    /// <summary>
    ///     What each letter can be replaced with when somebody is dodging the filter.
    /// </summary>
    private static readonly Dictionary<char, string> Lookalikes = new()
    {
        // Cyrillic
        { 'а', "a@4" }, { 'б', "b6" }, { 'в', "bv" }, { 'г', "gr" }, { 'д', "d" }, { 'е', "e3" }, { 'є', "e3" },
        { 'з', "z3" }, { 'и', "u" }, { 'і', "i1" }, { 'ї', "i1" }, { 'й', "u" }, { 'к', "k" }, { 'л', "l" },
        { 'м', "m" }, { 'н', "hn" }, { 'о', "o0" }, { 'п', "pn" }, { 'р', "pr" }, { 'с', "cs$" }, { 'т', "t7" },
        { 'у', "yu" }, { 'ф', "f" }, { 'х', "xh" }, { 'ч', "4" }, { 'ш', "w" },
        // Latin
        { 'a', "а@4" }, { 'b', "вб6" }, { 'c', "с" }, { 'e', "е3" }, { 'g', "г9" }, { 'h', "н" }, { 'i', "і1" },
        { 'k', "к" }, { 'l', "1" }, { 'm', "м" }, { 'n', "п" }, { 'o', "о0" }, { 'p', "р" }, { 'r', "г" },
        { 's', "ѕ5$" }, { 't', "т7" }, { 'u', "и" }, { 'x', "х" }, { 'y', "у" }, { 'z', "3" },
    };

    private readonly List<Regex> _plain = new();
    private readonly List<(Regex Regex, bool Cyrillic)> _bypass = new();
    private readonly List<Regex> _exceptions = new();

    /// <exception cref="ArgumentException">One of the regexes is invalid.</exception>
    public MRAutomodFilter(IEnumerable<string> words, IEnumerable<string> regexes, IEnumerable<string> exceptions)
    {
        foreach (var word in words)
        {
            AddWord(word);
        }

        foreach (var regex in regexes)
        {
            _plain.Add(new Regex(regex, Options, Timeout));
        }

        foreach (var exception in exceptions)
        {
            if (TryParse(exception, out var text, out var openStart, out var openEnd))
                _exceptions.Add(new Regex($"^{(openStart ? ".*" : "")}{PlainPattern(text)}{(openEnd ? ".*" : "")}$", Options, Timeout));
        }
    }

    /// <param name="message">The message to check, without a radio prefix.</param>
    /// <param name="match">The part of the message that violates the rule.</param>
    /// <param name="bypass">Whether the word was disguised.</param>
    /// <exception cref="RegexMatchTimeoutException"/>
    public bool TryMatch(string message, [NotNullWhen(true)] out string? match, out bool bypass)
    {
        bypass = false;

        // Stress marks are legitimate, so they are dropped before anything counts as a disguise.
        var plain = LimitRepeats(message.Replace("\u0301", string.Empty).Normalize(NormalizationForm.FormC));
        if (TryMatchPlain(plain, out match))
            return true;

        bypass = true;

        // Invisible characters, combining marks, fullwidth letters etc.
        var clean = LimitRepeats(RemoveInvisible(plain.Normalize(NormalizationForm.FormKC)));
        if (clean != plain && TryMatchPlain(clean, out match))
            return true;

        foreach (var (regex, cyrillic) in _bypass)
        {
            foreach (Match m in regex.Matches(clean))
            {
                if (!IsDisguised(m.Value, cyrillic) || IsException(clean, m))
                    continue;

                match = m.Value;
                return true;
            }
        }

        bypass = false;
        match = null;
        return false;
    }

    private void AddWord(string word)
    {
        if (!TryParse(word, out var text, out var openStart, out var openEnd))
            return;

        var start = openStart ? string.Empty : WordStart;
        var end = openEnd ? string.Empty : WordEnd;
        _plain.Add(new Regex($"{start}{PlainPattern(text)}{end}", Options, Timeout));

        if (text.Count(char.IsLetter) < MinBypassLetters)
            return;

        var cyrillic = text.Any(IsCyrillic);
        var units = text
            .Where(c => char.IsLetterOrDigit(c) || c == ' ')
            .Select(c => c == ' ' ? @"[\s\p{P}\p{S}]+" : BypassPattern(c))
            .ToArray();

        // w.o_r-d, w0rd. Whitespace isn't allowed here as it would join the ends of unrelated words.
        _bypass.Add((new Regex($"{start}{string.Join(@"[^\p{L}\p{N}\s]{0,3}", units)}{end}", Options, Timeout), cyrillic));

        // w o r d. Only if every single letter is separated.
        var letters = text.Where(char.IsLetterOrDigit).Select(BypassPattern);
        _bypass.Add((new Regex($@"{WordStart}{string.Join(@"[\s\p{P}\p{S}]{1,3}", letters)}{WordEnd}", Options, Timeout), cyrillic));
    }

    private static bool TryParse(string word, out string text, out bool openStart, out bool openEnd)
    {
        word = word.Trim();
        openStart = word.StartsWith('*');
        openEnd = word.EndsWith('*');
        text = Regex.Replace(word.Trim('*'), @"\s+", " ")
            .Trim()
            .Normalize(NormalizationForm.FormC)
            .ToLowerInvariant();

        return text.Length > 0;
    }

    /// <summary>
    ///     Matches the text as is, but allows stretched letters ("woooord")
    ///     and letters that people commonly swap without any ill intent.
    /// </summary>
    private static string PlainPattern(string text)
    {
        var builder = new StringBuilder();
        foreach (var c in text)
        {
            builder.Append(c switch
            {
                ' ' => @"[\s\p{P}]+",
                'і' or 'i' => "[іi]+",
                'е' or 'ё' => "[её]+",
                'г' or 'ґ' => "[гґ]+",
                _ when char.IsLetter(c) => $"{c}+",
                _ => Regex.Escape(c.ToString()),
            });
        }

        return builder.ToString();
    }

    private static string BypassPattern(char c)
    {
        if (!char.IsLetter(c))
            return c.ToString();

        var letters = $"[{c}{Lookalikes.GetValueOrDefault(c)}]";

        // "!" at the end of a word is just punctuation.
        if (c is 'і' or 'ї' or 'i' or 'l')
            letters = $@"(?:{letters}|[!|](?=\p{{L}}))";

        return $"{letters}+";
    }

    private bool TryMatchPlain(string text, [NotNullWhen(true)] out string? match)
    {
        foreach (var regex in _plain)
        {
            foreach (Match m in regex.Matches(text))
            {
                if (m.Length == 0 || IsException(text, m))
                    continue;

                match = m.Value;
                return true;
            }
        }

        match = null;
        return false;
    }

    /// <summary>
    ///     An ordinary word of another alphabet can be spelled entirely with lookalikes, that isn't a disguise.
    /// </summary>
    private static bool IsDisguised(string match, bool cyrillic)
    {
        var hasOwnLetter = false;
        var hasForeign = false;
        foreach (var c in match)
        {
            if (char.IsLetter(c) && IsCyrillic(c) == cyrillic)
                hasOwnLetter = true;
            else
                hasForeign = true;
        }

        return hasOwnLetter && hasForeign;
    }

    private bool IsException(string text, Match match)
    {
        if (_exceptions.Count == 0)
            return false;

        var start = match.Index;
        while (start > 0 && IsWordChar(text[start - 1]))
        {
            start--;
        }

        var end = match.Index + match.Length;
        while (end < text.Length && IsWordChar(text[end]))
        {
            end++;
        }

        var word = text[start..end];
        return _exceptions.Any(e => e.IsMatch(word));
    }

    private static bool IsWordChar(char c)
    {
        return char.IsLetterOrDigit(c) || c is '\'' or '’' or '-';
    }

    private static bool IsCyrillic(char c)
    {
        return c is >= '\u0400' and <= '\u052F';
    }

    private static string RemoveInvisible(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (char.GetUnicodeCategory(c) is not (UnicodeCategory.Format or UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark))
                builder.Append(c);
        }

        return builder.ToString();
    }

    /// <summary>
    ///     Shortens long runs of the same character to 3, which also keeps the regexes from backtracking over them.
    /// </summary>
    private static string LimitRepeats(string text)
    {
        var builder = new StringBuilder(text.Length);
        var run = 0;
        for (var i = 0; i < text.Length; i++)
        {
            run = i > 0 && char.ToLowerInvariant(text[i]) == char.ToLowerInvariant(text[i - 1]) ? run + 1 : 1;
            if (run <= 3 || char.IsDigit(text[i]))
                builder.Append(text[i]);
        }

        return builder.ToString();
    }
}
