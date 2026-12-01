using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Misaki;

namespace Emaki;

/// <summary>
/// Metadata returned by the E-Hentai <c>gdata</c> method.
/// </summary>
public sealed class Gallery : IPagedArtwork, ISerializable
{
    /// <summary>
    /// The gallery site used to load this metadata.
    /// </summary>
    [JsonPropertyName("site")]
    [JsonInclude]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [JsonConverter(typeof(JsonStringEnumConverter<GallerySite>))]
    public GallerySite Site { get; internal set; }

    [JsonPropertyName("gid")]
    public required long Gid { get; init; }

    [JsonPropertyName("token")]
    public required string GalleryToken { get; init; }

    [JsonPropertyName("title")]
    public required string Title { get; init; }

    [JsonPropertyName("title_jpn")]
    public string JapaneseTitle { get; init; } = "";

    [JsonPropertyName("category")]
    public string Category { get; init; } = "";

    [JsonPropertyName("thumb")]
    public Uri? ThumbnailUri { get; init; }

    [JsonPropertyName("uploader")]
    public string Uploader { get; init; } = "";

    [JsonPropertyName("posted")]
    public long Posted { get; init; }

    [JsonPropertyName("filecount")]
    public required int PageCount { get; init; }

    [JsonPropertyName("filesize")]
    public ulong FileSize { get; init; }

    [JsonPropertyName("expunged")]
    public bool Expunged { get; init; }

    [JsonPropertyName("rating")]
    public double Rating { get; init; }

    [JsonPropertyName("torrentcount")]
    public int TorrentCount { get; init; }

    [JsonPropertyName("torrents")]
    public IReadOnlyList<GalleryTorrent> Torrents { get; init; } = [];

    [JsonPropertyName("tags")]
    public IReadOnlyList<string> TagNames { get; init; } = [];

    [JsonPropertyName("parent_gid")]
    [JsonInclude]
    internal long? ParentGid { get; init; }

    [JsonPropertyName("parent_key")]
    [JsonInclude]
    internal string? ParentKey { get; init; }

    [JsonPropertyName("first_gid")]
    [JsonInclude]
    internal long? FirstGid { get; init; }

    [JsonPropertyName("first_key")]
    [JsonInclude]
    internal string? FirstKey { get; init; }

    [JsonPropertyName("current_gid")]
    [JsonInclude]
    internal long? CurrentGid { get; init; }

    [JsonPropertyName("current_key")]
    [JsonInclude]
    internal string? CurrentKey { get; init; }

    /// <summary>
    /// The preceding gallery in this version chain, when supplied by the site.
    /// </summary>
    [JsonIgnore]
    public GalleryId? ParentVersion => GetVersion(ParentGid, ParentKey);

    /// <summary>
    /// The first gallery in this version chain, when supplied by the site.
    /// </summary>
    [JsonIgnore]
    public GalleryId? FirstVersion => GetVersion(FirstGid, FirstKey);

    /// <summary>
    /// The current gallery in this version chain, when supplied by the site.
    /// </summary>
    [JsonIgnore]
    public GalleryId? CurrentVersion => GetVersion(CurrentGid, CurrentKey);

    [JsonIgnore]
    public string Id => FormattableString.Invariant($"{Gid}/{GalleryToken}");

    [JsonIgnore]
    public GalleryId Identifier => new(Gid, GalleryToken, Site);

    [JsonIgnore]
    public string Platform => EHentaiClient.PlatformKey;

    [JsonIgnore]
    public Uri WebsiteUri => new(GallerySites.BaseUri(Site), $"g/{Id}/");

    [JsonIgnore]
    public DateTimeOffset CreateDate => DateTimeOffset.FromUnixTimeSeconds(Posted);

    [field: AllowNull, MaybeNull]
    [JsonIgnore]
    public ILookup<ITagCategory, ITag> Tags => field ??= TagNames
        .Select(GalleryTag.Parse)
        .ToLookup(tag => tag.Category, ITag (tag) => tag);

    [field: AllowNull, MaybeNull]
    [JsonIgnore]
    public IReadOnlyList<IUser> Authors => field ??=
        [.. Tags[new TagCategory("artist")].Select(tag => GalleryUser.FromArtistTag(tag.Name, Site))];

    [field: AllowNull, MaybeNull]
    [JsonIgnore]
    public IReadOnlyList<IUser> Uploaders => field ??=
        Uploader is null or "" or "(Disowned)" ? [] : [GalleryUser.FromUploader(Uploader, Site)];

    [field: AllowNull, MaybeNull]
    [JsonIgnore]
    public IReadOnlyCollection<FileSource> Thumbnails => field ??=
        ThumbnailUri is null ? [] : [new FileSource(this, ThumbnailUri)];

    string IArtworkInfo.Description => "";

    Uri IArtworkInfo.AppUri => WebsiteUri;

    ImageType IArtworkInfo.ImageType => ImageType.ImageSet;

    SafeRating IArtworkInfo.SafeRating => Category is "Non-H" ? SafeRating.General : SafeRating.NotSpecified;

    bool IArtworkInfo.IsAiGenerated => TagNames.Any(tag => tag is "other:ai generated" or "ai generated")
        || Title.Contains("[AI Generated]", StringComparison.OrdinalIgnoreCase);

    int IArtworkInfo.TotalFavorite => -1;

    int IArtworkInfo.TotalView => -1;

    bool IArtworkInfo.IsFavorite => false;

    int IImageSize.Width => -1;

    int IImageSize.Height => -1;

    IReadOnlyDictionary<string, object> IArtworkInfo.AdditionalInfo =>
        new Dictionary<string, object>
        {
            [nameof(JapaneseTitle)] = JapaneseTitle,
            [nameof(Category)] = Category,
            [nameof(FileSize)] = FileSize,
            [nameof(Rating)] = Rating,
            [nameof(Expunged)] = Expunged
        };

    [JsonIgnore]
    public string SerializeKey => typeof(Gallery).FullName!;

    public string Serialize() => JsonSerializer.Serialize(this, EmakiJsonSerializerContext.Default.Gallery);

    public static Gallery Deserialize(string data) =>
        JsonSerializer.Deserialize(data, EmakiJsonSerializerContext.Default.Gallery)
        ?? throw new JsonException("Expected E-Hentai gallery metadata.");

    private GalleryId? GetVersion(long? gid, string? key) =>
        gid is > 0 && key is not null && GalleryId.IsValidToken(key) ? new GalleryId(gid.Value, key, Site) : null;
}
