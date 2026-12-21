using System.Text.RegularExpressions;

namespace VNLibrary.Core.Models;

/// <summary>
/// v1.80 the TV Library home's caption (the selected title at the upper left): when the original title can stand vertically beside the
/// title, the compact status / played / last session line and the short synopsis excerpt. Pure rules, no UI.
/// </summary>
public static partial class HomeCaption
{
    /// <summary>Characters drawn turned a quarter (as in vertical Japanese text): long vowel marks, dashes, brackets, ellipses.</summary>
    private const string Turned = "ー〜～…‥－—―-‐()（）「」『』【】〈〉《》［］[]=＝:：";

    /// <summary>
    /// The original title (or, when it has a subtitle, its main title) as a vertical column (one glyph per line; true = turn it a quarter), or null when it should stay horizontal:
    /// anything but Japanese / Chinese script (Latin letters, digits, spaces, "終ノ空 remake"), longer than <paramref name="maxChars"/>,
    /// or empty.
    /// </summary>
    public static List<(string Glyph, bool Turn)>? Vertical(string? original, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(original)) return null;
        var whole = Column(original.Trim(), maxChars);
        if (whole is not null) return whole;
        // a subtitle after a space or a wave dash ("素晴らしき日々 ～不連続存在～"): the main title alone, when that stands
        var parts = original.Trim().Split([' ', '　', '～', '〜', '~'], 2, StringSplitOptions.RemoveEmptyEntries);
        // only a subtitle in the same script is left out ("終ノ空 remake" keeps its Latin word: horizontal)
        if (parts.Length < 2 || parts[1].Any(char.IsAsciiLetterOrDigit)) return null;
        var main = parts[0].Trim();
        return main.Length >= 2 ? Column(main, maxChars) : null;
    }

    private static List<(string Glyph, bool Turn)>? Column(string s, int maxChars)
    {
        var e = System.Globalization.StringInfo.GetTextElementEnumerator(s);
        var list = new List<(string, bool)>();
        while (e.MoveNext())
        {
            string g = (string)e.Current;
            char c = g[0];
            bool cjk = c is >= '぀' and <= 'ヿ' // hiragana, katakana
                || c is >= '㐀' and <= '䶿' || c is >= '一' and <= '鿿' || c is >= '豈' and <= '﫿' // kanji
                || c is >= '　' and <= '〿' // CJK punctuation (、。々〜「」…)
                || c is >= '！' and <= '｠' // full-width forms
                || char.IsSurrogate(c);
            if (!cjk && !Turned.Contains(c)) return null;
            if (char.IsWhiteSpace(c)) return null;
            list.Add((g, Turned.Contains(c)));
        }
        if (list.Count == 0 || list.Count > maxChars) return null;
        // a title made only of punctuation and long marks is not worth a column
        return list.Any(x => !x.Item2) ? list : null;
    }

    /// <summary>
    /// A short excerpt of the synopsis: its first sentences up to about <paramref name="max"/> characters (whole sentences when the
    /// first one fits, else cut at a word with an ellipsis). Markup ([url=…]…[/url], [spoiler]…) and line breaks are removed; the
    /// source credit ("[From …]") is dropped. Empty when there is no text.
    /// </summary>
    public static string Excerpt(string? synopsis, int max = 200)
    {
        if (string.IsNullOrWhiteSpace(synopsis)) return "";
        var t = Spoiler().Replace(synopsis, " ");
        t = Credit().Replace(t, " ");
        t = Tags().Replace(t, "");
        t = Space().Replace(t, " ").Trim();
        if (t.Length <= max) return t;
        int end = -1;
        foreach (Match m in SentenceEnd().Matches(t))
        {
            int at = m.Index + 1;
            if (at > max) break;
            end = at;
        }
        if (end >= Math.Min(60, max / 3)) return t[..end].Trim();
        int cut = t.LastIndexOf(' ', Math.Min(max, t.Length - 1));
        if (cut < max / 2) cut = max;
        return t[..cut].TrimEnd(',', ';', ':', ' ', '-', '—') + "…";
    }

    /// <summary>"Reading · 7 h 37 min played · Last session 3 days ago" as parts (the first is the status).</summary>
    public static List<string> Meta(string status, string? played, string? lastSession)
    {
        var parts = new List<string> { status };
        if (!string.IsNullOrWhiteSpace(played)) parts.Add(played);
        if (!string.IsNullOrWhiteSpace(lastSession)) parts.Add($"Last session {lastSession}");
        return parts;
    }

    [GeneratedRegex(@"\[spoiler\].*?\[/spoiler\]", RegexOptions.IgnoreCase | RegexOptions.Singleline)] private static partial Regex Spoiler();
    [GeneratedRegex(@"\[(From|Source)[^\]]*\]", RegexOptions.IgnoreCase)] private static partial Regex Credit();
    [GeneratedRegex(@"\[/?[a-zA-Z]+(=[^\]]*)?\]")] private static partial Regex Tags();
    [GeneratedRegex(@"\s+")] private static partial Regex Space();
    [GeneratedRegex(@"[.!?。！？](?=\s|$)")] private static partial Regex SentenceEnd();
}
