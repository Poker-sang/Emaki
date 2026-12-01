using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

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
public sealed record GallerySearchTag(string Namespace, string Name);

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

    internal Uri GetPageUri()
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

        var parameters = new List<KeyValuePair<string, string>>();
        void Add(string name, string? value)
        {
            if (value is not null)
                parameters.Add(new(name, value));
        }
        Add("f_search", GetSearchText());
        if (IncludedCategories is { } categories)
            Add("f_cats", ((int) (GalleryCategories.All ^ categories)).ToString(CultureInfo.InvariantCulture));
        Add("f_sh", ExpungedOnly ? "on" : null);
        Add("f_sto", WithTorrentsOnly ? "on" : null);
        Add("f_spf", MinimumPages?.ToString(CultureInfo.InvariantCulture));
        Add("f_spt", MaximumPages?.ToString(CultureInfo.InvariantCulture));
        Add("f_srdd", MinimumRating is > 1 ? MinimumRating.Value.ToString(CultureInfo.InvariantCulture) : null);
        Add("f_sfl", DisableLanguageFilter ? "on" : null);
        Add("f_sfu", DisableUploaderFilter ? "on" : null);
        Add("f_sft", DisableTagFilter ? "on" : null);
        Add("favcat", FavoriteFolder?.ToString(CultureInfo.InvariantCulture));
        Add("next", NextCursor);
        Add("prev", PreviousCursor);
        Add("seek", SeekDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

        var path = List switch
        {
            GalleryList.FrontPage => "",
            GalleryList.Popular => "popular",
            GalleryList.Watched => "watched",
            GalleryList.Favorites => "favorites.php",
            _ => throw new ArgumentOutOfRangeException(nameof(List))
        };
        var query = string.Join('&', parameters.Select(pair => $"{pair.Key}={Uri.EscapeDataString(pair.Value)}"));
        return new Uri(EHentaiClient.GalleryBaseUri, query.Length is 0 ? path : $"{path}?{query}");
    }

    private string? GetSearchText()
    {
        if (Tags.Count is 0 && Language is null)
            return Keyword;
        var terms = new List<string>();
        if (!string.IsNullOrWhiteSpace(Keyword))
            terms.Add(Keyword);
        foreach (var tag in Tags)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(tag.Namespace);
            ArgumentException.ThrowIfNullOrWhiteSpace(tag.Name);
            if (!tag.Namespace.All(char.IsAsciiLetter) || tag.Name.Contains('"'))
                throw new ArgumentException("Expected a namespace and an unquoted tag name.", nameof(Tags));
            terms.Add($"{tag.Namespace}:\"{tag.Name}$\"");
        }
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
