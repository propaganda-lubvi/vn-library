namespace VNLibrary.Core.Vndb;

/// <summary>
/// v1.83 which installment an edition is, told apart by stable identifiers only. An installed Steam or local edition, the VNDB work it
/// is linked to and the series member chosen on the shelf are three different things: a Steam release that VNDB files under the parent
/// work (ef - a fairy tale of the two.) is one of its Steam parts by its AppID, never by a similar name or the parent's shared metadata.
/// </summary>
public static class SeriesIdentity
{
    /// <summary>"part N of M" for a numbered member of the ordered main series; null for a parent, an unnumbered entry or a lone part.</summary>
    public static string? PartLabel(IReadOnlyList<SeriesPart>? mainParts, int currentIndex) =>
        mainParts is { Count: > 1 } && currentIndex >= 0 && currentIndex < mainParts.Count ? $"part {currentIndex + 1} of {mainParts.Count}" : null;

    /// <summary>The current member: a Steam part by the edition's AppID ("steam:1144300"), else the part that is the linked work itself;
    /// -1 when the edition is neither (it is linked to the parent: no part is claimed).</summary>
    public static int CurrentIndex(IReadOnlyList<SeriesPart> parts, int? editionApp, string? linkedWorkId)
    {
        if (editionApp is int app && app > 0)
        {
            int byApp = parts.ToList().FindIndex(p => p.Id == $"steam:{app}");
            if (byApp >= 0) return byApp;
        }
        if (linkedWorkId is { Length: > 0 } w) return parts.ToList().FindIndex(p => string.Equals(p.Id, w, StringComparison.OrdinalIgnoreCase));
        return -1;
    }

    /// <summary>A member's cover: the library edition of that exact member (by its id), then its saved poster, then its own VNDB / Steam
    /// image. The parent's cover is never used for a member; null keeps the placeholder.</summary>
    public static string? CoverFor(SeriesPart part, Func<string, string?> editionCover, Func<string, string?> savedPoster, Func<string, string?> ownImage) =>
        editionCover(part.Id) ?? savedPoster(part.Id) ?? ownImage(part.Id);
}
