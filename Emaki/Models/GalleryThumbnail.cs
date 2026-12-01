using System;
using System.Drawing;

namespace Emaki;

/// <summary>
/// A preview tile from the gallery's thumbnail index.
/// </summary>
public sealed class GalleryThumbnail
{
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
}
