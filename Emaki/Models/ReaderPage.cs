using System;
using Misaki;

namespace Emaki;

/// <summary>
/// The file links and metadata returned by the E-Hentai reader for one page.
/// </summary>
public sealed class ReaderPage
{
    public required Uri Uri { get; init; }

    public required long Gid { get; init; }

    /// <summary>
    /// Zero-based index of this image in its gallery.
    /// </summary>
    public required int PageIndex { get; init; }

    /// <summary>
    /// The image served by the reader for normal viewing.
    /// </summary>
    public required ReaderImage Display { get; init; }

    /// <summary>
    /// The separate original file offered by the site, when available.
    /// </summary>
    public ReaderImage? Original { get; init; }

    public string? UploadFileName { get; init; }

    public string? ImageHash { get; init; }

    /// <summary>
    /// The key offered by the site to retry the display image using a different server.
    /// </summary>
    public string? ReloadKey { get; init; }

    internal ArtworkPage ToArtworkPage(GalleryThumbnail thumbnail, bool useOriginalImages)
    {
        var display = Display.ToFileSource();
        var original = useOriginalImages && Original is { } file ? file.ToFileSource() : display;
        return new ArtworkPage(display, original)
        {
            Previews = thumbnail.ToPageSource() is { } preview ? [preview, display] : [display]
        };
    }
}
