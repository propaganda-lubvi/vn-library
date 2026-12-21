using VNLibrary.Core.Models;

namespace VNLibrary.Core.Vndb;

/// <summary>
/// v1.75 the facts every TV Details route shows the same way (Library, Discover, Want to read, Series parts): the kicker
/// ("TEAM SALVATO · 2017"), VNDB rating, estimated length and languages. Only known values: an unknown field is left out
/// (never a placeholder). The estimated VNDB length is separate from the user's own recorded play time (<see cref="PlayedState"/>).
/// </summary>
public static class DetailsFacts
{
    public sealed record Fact(string Label, string Value, string? Note = null, IReadOnlyList<string>? Parts = null);

    /// <summary>"Overflow · 2005" (developer first, then the release year); empty when neither is known.</summary>
    public static string Kicker(IEnumerable<string?>? developers, string? released)
    {
        string? dev = developers?.FirstOrDefault(d => !string.IsNullOrWhiteSpace(d))?.Trim();
        string? year = Year(released);
        return string.Join("  ·  ", new[] { dev, year }.Where(x => !string.IsNullOrWhiteSpace(x)));
    }

    /// <summary>The release year ("2005"), or null for TBA / unknown.</summary>
    public static string? Year(string? released) =>
        released is { Length: >= 4 } r && int.TryParse(r[..4], out int y) && y > 1970 ? r[..4] : null;

    /// <summary>"about 27 h" from VNDB's vote average, else the length category's name ("Long"), else null.</summary>
    public static string? Length(int? minutes, int lengthVotes, int? category)
    {
        // a vote average needs votes behind it (VNDB reports 0 minutes / 0 votes for works nobody timed)
        if (minutes is int m && m > 0 && lengthVotes != 0) return m >= 120 ? $"about {Math.Round(m / 60.0):0} h" : $"about {m} min";
        if (category is int c && c > 0) return VndbDiscovery.LengthName(c);
        return null;
    }

    /// <summary>The distinct base language codes in display order (English and Russian first; zh-Hans and zh-Hant are one "ZH").</summary>
    public static IReadOnlyList<string> LanguageParts(IEnumerable<string>? codes)
    {
        if (codes is null) return [];
        return LanguageOrder.Order(codes).Select(c => c.Split('-')[0].ToUpperInvariant()).Where(c => c.Length > 0).Distinct().ToList();
    }

    /// <summary>The written row for the first <paramref name="lead"/> codes and the count of the rest: "EN · RU · JA  +5".</summary>
    public static string LanguagesText(IReadOnlyList<string> codes, int lead) =>
        string.Join(" · ", codes.Take(lead)) + (codes.Count > lead ? $"  +{codes.Count - lead}" : "");

    /// <summary>
    /// Language codes as one short row, deduplicated by base language (zh-Hans and zh-Hant are one "ZH"), English and Russian first:
    /// "EN · RU · JA  +5". Null when none are known.
    /// </summary>
    public static string? Languages(IEnumerable<string>? codes, int lead = 3)
    {
        var bases = LanguageParts(codes);
        if (bases.Count == 0) return null;
        return LanguagesText(bases, lead);
    }

    /// <summary>"★ 6.6" (VNDB's 10–100 scale shown out of 10), with the vote count as a note.</summary>
    public static Fact? Rating(double? rating, int votes) =>
        rating is double r && r > 0 ? new Fact("VNDB rating", $"★ {r / 10:0.0}", votes > 0 ? $"{votes:N0} votes" : null) : null;

    /// <summary>The facts row in its fixed order: VNDB rating, Length, Languages (only those known).</summary>
    public static List<Fact> Build(double? rating, int votes, int? minutes, int lengthVotes, int? category, IEnumerable<string>? languages)
    {
        var f = new List<Fact>();
        if (Rating(rating, votes) is { } r) f.Add(r);
        if (Length(minutes, lengthVotes, category) is { } l) f.Add(new Fact("Length", l));
        if (Languages(languages) is { } g) f.Add(new Fact("Languages", g, null, LanguageParts(languages)));
        return f;
    }
}

/// <summary>
/// v1.75 the user's own record of a library title, shown once in Details: recorded play time and the last session are separate
/// facts. A dated session without a recorded duration (a Steam last-played date, an import) is "No time recorded", never
/// "Not played yet" beside a Last session date. The manual reading status is independent of both.
/// </summary>
public static class PlayedState
{
    public static string Played(long? seconds, DateTime? lastPlayedUtc) =>
        seconds is long s && s > 0 ? PlayTimeText.Duration(TimeSpan.FromSeconds(s))
        : lastPlayedUtc is not null ? "No time recorded"
        : "Not played yet";
}
