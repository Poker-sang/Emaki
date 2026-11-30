using System;
using System.Collections.Generic;
using System.Linq;
using Misaki;

namespace Emaki;

/// <summary>A reader page with the image currently served for this session.</summary>
public sealed class GalleryPage(
    Gallery gallery,
    int setIndex,
    Uri pageUri,
    Uri imageUri,
    int width = -1,
    int height = -1,
    ulong byteSize = 0,
    Uri? thumbnailUri = null) : ISingleImage
{
    public Gallery Gallery { get; } = gallery;

    public int SetIndex { get; } = setIndex;

    public Uri WebsiteUri { get; } = pageUri;

    public Uri ImageUri { get; } = imageUri;

    public int Width { get; } = width;

    public int Height { get; } = height;

    public ulong ByteSize { get; } = byteSize;

    /// <summary>The original download offered on the reader page, if available for this session.</summary>
    public ImageFrame? OriginalImage { get; init; }

    public IReadOnlyCollection<IImageFrame> Thumbnails { get; } =
        [thumbnailUri is null
            ? new ImageFrame { ImageUri = imageUri, Width = width, Height = height, ByteSize = byteSize }
            : new ImageFrame { ImageUri = thumbnailUri }];

    private IArtworkInfo Artwork => Gallery;

    public string Id => Gallery.Id;

    public string Platform => Gallery.Platform;

    public string Title => Gallery.Title;

    public DateTimeOffset CreateDate => Gallery.CreateDate;

    public ILookup<ITagCategory, ITag> Tags => Gallery.Tags;

    public IPreloadableList<IUser> Authors => Gallery.Authors;

    public IPreloadableList<IUser> Uploaders => Gallery.Uploaders;

    Uri IArtworkInfo.AppUri => WebsiteUri;

    string IArtworkInfo.Description => Artwork.Description;

    ImageType IArtworkInfo.ImageType => ImageType.SingleImage;

    SafeRating IArtworkInfo.SafeRating => Artwork.SafeRating;

    bool IArtworkInfo.IsAiGenerated => Artwork.IsAiGenerated;

    int IArtworkInfo.TotalFavorite => Artwork.TotalFavorite;

    int IArtworkInfo.TotalView => Artwork.TotalView;

    bool IArtworkInfo.IsFavorite => Artwork.IsFavorite;

    IReadOnlyDictionary<string, object> IArtworkInfo.AdditionalInfo => Artwork.AdditionalInfo;
}
