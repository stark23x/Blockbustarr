using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Mediarr.Core;

/// <summary>
/// Fix-match search rules: titles are shown in English where one exists, and a result only
/// counts as a match when one of the main words of the search appears as a whole word in it.
/// </summary>
public static class TitleMatch
{
    static readonly HashSet<string> Small = new(StringComparer.Ordinal)
    { "the", "a", "an", "of", "and", "or", "on", "in", "at", "to", "for", "with", "by", "from", "vs", "&" };

    /// <summary>Lower case, accents removed, apostrophes dropped, other punctuation turned into spaces.</summary>
    public static List<string> Words(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return new();
        var d = s.Normalize(NormalizationForm.FormD);
        var b = new StringBuilder(d.Length);
        foreach (var ch in d)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.NonSpacingMark) continue;
            if (ch is '\'' or '’' or '‘' or '`') continue;
            b.Append(char.IsLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : ' ');
        }
        return b.ToString().Normalize(NormalizationForm.FormC).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    /// <summary>The words of a search that have to match. Small words are dropped unless that leaves nothing.</summary>
    public static List<string> MainWords(string? q)
    {
        var w = Words(q);
        var main = w.Where(x => !Small.Contains(x)).ToList();
        return main.Count > 0 ? main : w;
    }

    /// <summary>A search that is just an id (digits, or an IMDb tt number) isn't filtered.</summary>
    public static bool IsId(string q) => Regex.IsMatch(q.Trim(), "^(tt)?[0-9]{1,10}$", RegexOptions.IgnoreCase);

    public static bool Matches(IReadOnlyCollection<string> main, string? title)
    {
        if (main.Count == 0) return true;
        var tw = Words(title).ToHashSet(StringComparer.Ordinal);
        return main.Any(tw.Contains);
    }

    /// <summary>Split results into those that pass the word rule and the looser rest, keeping order.</summary>
    public static (List<ShowHit> Strict, List<ShowHit> Looser) Filter(string q, IEnumerable<ShowHit> hits)
    {
        var all = hits.ToList();
        if (IsId(q)) return (all, new());
        var main = MainWords(q);
        var strict = all.Where(h => Matches(main, h.Name)).ToList();
        return (strict, all.Except(strict).ToList());
    }

    static bool HasLatin(string s) => s.Any(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z');
    static bool NonLatinLetters(string s) => s.Any(c => char.IsLetter(c) && c > 'ɏ');

    /// <summary>
    /// TMDB, asked for en-US, gives the English title when it has one and otherwise falls back to the
    /// original. A fallback in a non-Latin script means there's no English title.
    /// </summary>
    public static (string Name, bool NoEnglish, string? Original) TmdbTitle(string? name, string? original, string? lang)
    {
        var n = string.IsNullOrWhiteSpace(name) ? original ?? "?" : name!;
        var o = string.IsNullOrWhiteSpace(original) ? null : original;
        if (lang == "en") return (n, false, null);
        var fellBack = o != null && string.Equals(n, o, StringComparison.Ordinal);
        if (fellBack && NonLatinLetters(n) && !HasLatin(n)) return (n, true, null);
        return (n, false, o != null && !fellBack ? o : null);
    }

    /// <summary>TVDB: the English translation if there is one; else the name if the show is English; else no English title.</summary>
    public static (string Name, bool NoEnglish, string? Original) TvdbTitle(string? name, string? eng, string? lang)
    {
        var n = string.IsNullOrWhiteSpace(name) ? null : name;
        if (!string.IsNullOrWhiteSpace(eng)) return (eng!, false, n != null && n != eng ? n : null);
        if (lang is null or "eng") return (n ?? "?", false, null);
        return (n ?? "?", true, null);
    }
}
