using System;
using System.Text.Json.Serialization;

namespace Emaki.Net.Requests;

internal sealed class GallerySearchQuery
{
    [JsonPropertyName("f_search")]
    public string? SearchText { get; init; }

    [JsonPropertyName("f_cats")]
    public int? ExcludedCategories { get; init; }

    [JsonPropertyName("f_sh")]
    public string? Expunged { get; init; }

    [JsonPropertyName("f_sto")]
    public string? WithTorrents { get; init; }

    [JsonPropertyName("f_spf")]
    public int? MinimumPages { get; init; }

    [JsonPropertyName("f_spt")]
    public int? MaximumPages { get; init; }

    [JsonPropertyName("f_srdd")]
    public int? MinimumRating { get; init; }

    [JsonPropertyName("f_sfl")]
    public string? DisableLanguageFilter { get; init; }

    [JsonPropertyName("f_sfu")]
    public string? DisableUploaderFilter { get; init; }

    [JsonPropertyName("f_sft")]
    public string? DisableTagFilter { get; init; }

    [JsonPropertyName("favcat")]
    public int? FavoriteFolder { get; init; }

    [JsonPropertyName("next")]
    public string? NextCursor { get; init; }

    [JsonPropertyName("prev")]
    public string? PreviousCursor { get; init; }

    [JsonPropertyName("seek")]
    public DateOnly? SeekDate { get; init; }
}

internal sealed record GalleryQuery(
    [property: JsonPropertyName("gid")] long GalleryId,
    [property: JsonPropertyName("t")] string Token,
    [property: JsonPropertyName("act")] string? Action = null);

internal sealed record RankingQuery(
    [property: JsonPropertyName("tl")] int Period,
    [property: JsonPropertyName("p")] int Page);

internal sealed record HashSearchQuery(
    [property: JsonPropertyName("f_shash")] string ImageHash);

internal sealed record FavoriteSortQuery(
    [property: JsonPropertyName("inline_set")] string SortOrder);

internal sealed record ForumLoginQuery(
    [property: JsonPropertyName("act")] string Action,
    [property: JsonPropertyName("CODE")] string Code);

internal sealed record ForumMemberQuery(
    [property: JsonPropertyName("showuser")] long MemberId);

internal sealed record ExchangeQuery(
    [property: JsonPropertyName("t")] string Currency);

internal sealed record TagSetQuery(
    [property: JsonPropertyName("tagset")] int SetId);

internal sealed record GalleryDetailsQuery(
    [property: JsonPropertyName("p")] int? Page = null,
    [property: JsonPropertyName("hc")] int? ShowAllComments = null);

internal sealed record ReaderReloadQuery(
    [property: JsonPropertyName("nl")] string ReloadKey);
