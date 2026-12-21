namespace VNLibrary.Core.Models;

/// <summary>
/// v1.25 built-in smart collections: saved filters over the library's own data (favourite flag, reading status, last played,
/// source). Membership is computed, so it follows every change to a game at once; manual collections are untouched. Each has a
/// fixed id (so the shown collection survives a restart) and a plain rule shown on its tile and header.
/// </summary>
public static class SmartCollections
{
    public sealed record Smart(Guid Id, string Name, string Rule, string Glyph, Func<LibraryEntry, DateTime, bool> Match);

    /// <summary>How recent "Recently played" is.</summary>
    public static readonly TimeSpan RecentWindow = TimeSpan.FromDays(14);

    public static readonly Smart Favorites = new(new("5a3e0001-0000-4000-8000-00000000f001"), "Favorites", "Marked as favorite", "", (e, _) => e.Favorite);
    public static readonly Smart Reading = new(new("5a3e0001-0000-4000-8000-00000000f002"), "Reading", "Reading status is Reading", "", (e, _) => e.ReadingStatus == ReadingStatus.Reading);
    public static readonly Smart OnHold = new(new("5a3e0001-0000-4000-8000-00000000f003"), "On hold", "Reading status is On hold", "", (e, _) => e.ReadingStatus == ReadingStatus.OnHold);
    public static readonly Smart Unfinished = new(new("5a3e0001-0000-4000-8000-00000000f004"), "Unfinished", "Played at least once, not Finished", "",
        (e, _) => e.LastPlayedUtc is not null && e.ReadingStatus != ReadingStatus.Finished);
    public static readonly Smart Recent = new(new("5a3e0001-0000-4000-8000-00000000f005"), "Recently played", "Played in the last 14 days", "",
        (e, now) => e.LastPlayedUtc is DateTime t && now - t <= RecentWindow && t <= now.AddMinutes(5));
    public static readonly Smart Steam = new(new("5a3e0001-0000-4000-8000-00000000f006"), "Steam", "Steam editions", "", (e, _) => e.Source == EntrySource.Steam);
    public static readonly Smart Local = new(new("5a3e0001-0000-4000-8000-00000000f007"), "Local games", "Non-Steam games" /* v1.77 was "On this PC" (same id and rule: non-Steam entries only) */, "", (e, _) => e.Source == EntrySource.Local);

    public static readonly IReadOnlyList<Smart> All = [Favorites, Reading, OnHold, Unfinished, Recent, Steam, Local];

    public static Smart? Get(Guid? id) => id is Guid g ? All.FirstOrDefault(s => s.Id == g) : null;

    /// <summary>
    /// v1.65 the built-in's name and rule as the shelf shows them. Game Shelf uses game wording: the in-progress status (stored as
    /// <see cref="ReadingStatus.Reading"/>, the same value either shelf saves) is "Playing" there; On hold keeps its name with a game
    /// description; the edition rules say games. Ids and matches never change, so saved statuses and the shown collection are kept.
    /// </summary>
    public static Smart For(Smart s, bool games)
    {
        if (!games) return s;
        string? name = null, rule = null;
        if (s.Id == Reading.Id) { name = "Playing"; rule = "Games with the status Playing (in progress)"; }
        else if (s.Id == OnHold.Id) rule = "Games with the status On hold (paused for now)";
        else if (s.Id == Unfinished.Id) rule = "Played at least once, not Finished";
        else if (s.Id == Steam.Id) rule = "Games on Steam";
        else if (s.Id == Local.Id) rule = "Non-Steam games";
        return name is null && rule is null ? s : s with { Name = name ?? s.Name, Rule = rule ?? s.Rule };
    }

    /// <summary>v1.65 <see cref="Get"/> with the shelf's wording (<see cref="For"/>).</summary>
    public static Smart? Get(Guid? id, bool games) => Get(id) is { } s ? For(s, games) : null;

    public static bool IsSmart(Guid? id) => Get(id) is not null;

    public static bool Matches(Guid id, LibraryEntry e, DateTime nowUtc) => Get(id) is { } s && s.Match(e, nowUtc);
}
