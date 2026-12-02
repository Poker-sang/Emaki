using System;
using System.Collections.Generic;
using System.Linq;
using Emaki.Net;
using Emaki.Net.Requests;

namespace Emaki;

public enum GalleryList
{
    FrontPage,
    Popular,
    Watched,
    Favorites
}

[Flags]
public enum GalleryCategories
{
    None = 0,
    Misc = 1,
    Doujinshi = 2,
    Manga = 4,
    ArtistCg = 8,
    GameCg = 16,
    ImageSet = 32,
    Cosplay = 64,
    AsianPorn = 128,
    NonH = 256,
    Western = 512,
    All = 1023
}

public enum GalleryRankPeriod
{
    Day = 15,
    Month = 13,
    Year = 12,
    AllTime = 11
}

/// <summary>
/// An exact namespace and tag name, such as artist and the artist's name.
/// </summary>
public sealed record GallerySearchTag(string Namespace, string Name)
{
    /// <summary>
    /// Formats this tag as an exact match for a gallery search expression.
    /// </summary>
    public string ToSearchTerm()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Namespace);
        ArgumentException.ThrowIfNullOrWhiteSpace(Name);
        if (!Namespace.All(char.IsAsciiLetter) || Name.Contains('"'))
            throw new ArgumentException("Expected a namespace and an unquoted tag name.");
        return $"{Namespace}:\"{Name}$\"";
    }
}

/// <summary>
/// Filters and position for a site gallery list. Keywords use E-Hentai's search syntax.
/// A null category mask uses the site's defaults. Folder indices run from zero through nine.
/// </summary>
public sealed record GallerySearchOptions
{
    public GalleryList List { get; init; }
    public string? Keyword { get; init; }
    public IReadOnlyList<GallerySearchTag> Tags { get; init; } = [];
    public string? Language { get; init; }
    public GalleryCategories? IncludedCategories { get; init; }
    public int? MinimumPages { get; init; }
    public int? MaximumPages { get; init; }
    public int? MinimumRating { get; init; }
    public bool ExpungedOnly { get; init; }
    public bool WithTorrentsOnly { get; init; }
    public bool DisableLanguageFilter { get; init; }
    public bool DisableUploaderFilter { get; init; }
    public bool DisableTagFilter { get; init; }
    public int? FavoriteFolder { get; init; }
    public DateOnly? SeekDate { get; init; }
    public string? NextCursor { get; init; }
    public string? PreviousCursor { get; init; }

    internal Uri GetPageUri(GallerySite site)
    {
        if (IncludedCategories is { } mask && (mask & ~GalleryCategories.All) != 0)
            throw new ArgumentOutOfRangeException(nameof(IncludedCategories));
        if (MinimumRating is < 1 or > 5)
            throw new ArgumentOutOfRangeException(nameof(MinimumRating));
        if (MinimumPages is < 0 || MaximumPages is < 0 || MinimumPages > MaximumPages)
            throw new ArgumentOutOfRangeException(nameof(MinimumPages), "Expected a non-negative, ordered page range.");
        if (FavoriteFolder is < 0 or > 9)
            throw new ArgumentOutOfRangeException(nameof(FavoriteFolder));
        if (FavoriteFolder.HasValue && List != GalleryList.Favorites)
            throw new ArgumentException("Folder filters apply to the favorites list.", nameof(FavoriteFolder));
        if (NextCursor is not null && PreviousCursor is not null)
            throw new ArgumentException("Choose a single paging direction.");
        if (List is GalleryList.Popular or GalleryList.Favorites && (IncludedCategories.HasValue || MinimumPages.HasValue
            || MaximumPages.HasValue || MinimumRating.HasValue || ExpungedOnly || WithTorrentsOnly
            || DisableLanguageFilter || DisableUploaderFilter || DisableTagFilter))
            throw new ArgumentException("Gallery filters apply to the front page and watched list.");

        var query = new GallerySearchQuery
        {
            SearchText = GetSearchText(),
            ExcludedCategories = IncludedCategories is { } categories ? (int) (GalleryCategories.All ^ categories) : null,
            Expunged = ExpungedOnly ? "on" : null,
            WithTorrents = WithTorrentsOnly ? "on" : null,
            MinimumPages = MinimumPages,
            MaximumPages = MaximumPages,
            MinimumRating = MinimumRating is > 1 ? MinimumRating : null,
            DisableLanguageFilter = DisableLanguageFilter ? "on" : null,
            DisableUploaderFilter = DisableUploaderFilter ? "on" : null,
            DisableTagFilter = DisableTagFilter ? "on" : null,
            FavoriteFolder = FavoriteFolder,
            NextCursor = NextCursor,
            PreviousCursor = PreviousCursor,
            SeekDate = SeekDate
        };
        var path = List switch
        {
            GalleryList.FrontPage => "",
            GalleryList.Popular => "popular",
            GalleryList.Watched => "watched",
            GalleryList.Favorites => "favorites.php",
            _ => throw new ArgumentOutOfRangeException(nameof(List))
        };
        return RequestEncoding.Query(
            new Uri(GallerySites.BaseUri(site), path),
            query,
            EmakiJsonSerializerContext.Default.GallerySearchQuery);
    }

    private string? GetSearchText()
    {
        if (Tags.Count is 0 && Language is null)
            return Keyword;
        var terms = new List<string>();
        if (!string.IsNullOrWhiteSpace(Keyword))
            terms.Add(Keyword);
        terms.AddRange(Tags.Select(tag => tag.ToSearchTerm()));
        if (Language is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(Language);
            if (Language.Contains('"'))
                throw new ArgumentException("Expected an unquoted language name.", nameof(Language));
            terms.Add($"language:\"{Language}\"");
        }
        return string.Join(' ', terms);
    }
}
