using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace VNLibrary.Controls;

/// <summary>
/// v1.31 a synopsis preview that ends cleanly: the longest beginning of the text, cut at a word boundary with "…", that fits in
/// <c>lines</c> lines of the given TextBlock's font, size, line height and the real width (measured, not a character count).
/// </summary>
public static class SynopsisFit
{
    public static (string Text, bool Cut) Fit(string full, TextBlock style, double width, int lines)
    {
        full = full.Trim();
        if (full.Length == 0 || width <= 0 || lines <= 0) return (full, false);
        double lh = double.IsNaN(style.LineHeight) || style.LineHeight <= 0 ? style.FontSize * 1.33 : style.LineHeight;
        double limit = lines * lh + 0.5;
        double dip = 1;
        try { dip = VisualTreeHelper.GetDpi(style).PixelsPerDip; } catch { }
        var face = new Typeface(style.FontFamily, style.FontStyle, style.FontWeight, style.FontStretch);
        double Height(string s)
        {
            var ft = new FormattedText(s, CultureInfo.CurrentUICulture, style.FlowDirection, face, style.FontSize, Brushes.White, dip)
            {
                MaxTextWidth = width, LineHeight = lh, Trimming = TextTrimming.None,
            };
            return ft.Height;
        }
        if (Height(full) <= limit) return (full, false);
        // v1.74 the source credit ("[From Steam]") is attribution, not story text: when the story text fits, the preview is complete (no
        // "…", no Read more) and ends with the story's own punctuation; a cut never counts the credit either
        var (body, _) = Core.Vndb.SynopsisCredit.Split(full);
        if (body.Length == 0) body = full;
        if (Height(body) <= limit) return (body, false);
        full = body;
        // Candidate cut points: the ends of words (before spaces and line breaks), searched for the longest that fits with "…".
        var cuts = new List<int>();
        for (int i = 1; i < full.Length; i++)
            if (char.IsWhiteSpace(full[i]) && !char.IsWhiteSpace(full[i - 1])) cuts.Add(i);
        int lo = 0, hi = cuts.Count - 1, best = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            if (Height(Preview(full, cuts[mid])) <= limit) { best = mid; lo = mid + 1; } else hi = mid - 1;
        }
        if (best < 0)
        {
            // One very long word: fall back to characters so something still shows.
            int n = full.Length;
            while (n > 1 && Height(full[..n] + "…") > limit) n = Math.Max(1, n * 3 / 4);
            return (full[..n].TrimEnd() + "…", true);
        }
        string atWord = Preview(full, cuts[best]);
        // v1.74.1 a clean sentence ending when one is close: the last sentence that ends inside the word cut, ending with its own full stop
        // (no "…"), used when it keeps at least 70 % of the word cut's text and loses no more than one line of the preview
        int sentence = LastSentenceEnd(full, cuts[best]);
        if (sentence > 0)
        {
            string clean = full[..sentence].TrimEnd();
            double hw = Height(atWord), hs = Height(clean);
            if (clean.Length >= 0.7 * atWord.Length && hs >= hw - lh - 0.5 && hs <= limit) return (clean, true);
        }
        return (atWord, true);
    }

    /// <summary>The end (exclusive) of the last sentence that finishes at or before <paramref name="limit"/>: ". ! ? 。 ！ ？" (or "…" / "...")
    /// with any closing quotes or brackets, followed by a line break, or by a space and a capital letter, digit or opening quote; 0 if none.</summary>
    internal static int LastSentenceEnd(string text, int limit)
    {
        for (int i = Math.Min(limit, text.Length) - 1; i > 0; i--)
        {
            char c = text[i];
            if (c is not ('.' or '!' or '?' or '。' or '！' or '？' or '…')) continue;
            int end = i + 1;
            while (end < text.Length && end <= limit && text[end] is '"' or '\'' or '”' or '’' or ')' or '」' or '』') end++;
            if (end > limit) continue;
            if (c is '。' or '！' or '？') return end;
            if (end >= text.Length) return end;
            if (text[end] is '\n' or '\r') return end;
            if (text[end] != ' ') continue;
            int k = end; while (k < text.Length && text[k] == ' ') k++;
            if (k >= text.Length) return end;
            char n = text[k];
            if (char.IsUpper(n) || char.IsDigit(n) || n is '"' or '“' or '\'' or '‘' or '「' or '『' or '(' || n > 0x2E80) return end;
        }
        return 0;
    }

    private static string Preview(string full, int end) => full[..end].TrimEnd(' ', ',', ';', ':', '.', '…', '—', '-', '\n', '\r', '\t') + "…";
}
