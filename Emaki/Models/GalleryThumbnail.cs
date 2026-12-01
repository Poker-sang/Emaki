using System;
using System.Drawing;
using Misaki;

namespace Emaki;

/// <summary>
/// A preview tile from the gallery's thumbnail index.
/// </summary>
public sealed class GalleryThumbnail
{
    internal bool UsesSpriteSheet { get; init; }

    /// <summary>
    /// Zero-based index of this image in its gallery.
    /// </summary>
    public required int PageIndex { get; init; }

    public required Uri ReaderUri { get; init; }

    /// <summary>
    /// The standalone thumbnail or the sprite sheet containing this preview.
    /// </summary>
    public Uri? ImageUri { get; init; }

    /// <summary>
    /// Width of the preview in pixels, when specified by the site.
    /// </summary>
    public int? Width { get; init; }

    /// <summary>
    /// Height of the preview in pixels, when specified by the site.
    /// </summary>
    public int? Height { get; init; }

    /// <summary>
    /// The source rectangle in pixels, measured from the top left of the sprite sheet.
    /// </summary>
    public Rectangle? Crop { get; init; }

    public string? UploadFileName { get; init; }

    public string? OriginalImageHash { get; init; }

    internal PageSource? ToPageSource()
    {
        if (ImageUri is null)
            return null;
        if (Crop is { } region)
            return new SpriteRegionSource(ImageUri, region);
        // Without a usable crop a sprite cannot represent an individual page.
        return UsesSpriteSheet ? null : new FileSource(new ImageSize(Width ?? -1, Height ?? -1), ImageUri);
    }
}
