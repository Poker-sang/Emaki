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

    public required ReaderImage Display { get; init; }

    public ReaderImage? Original { get; init; }

    public string? UploadFileName { get; init; }

    public string? ImageHash { get; init; }

    /// <summary>
    /// The key offered by the site to retry the display image using a different server.
    /// </summary>
    public string? ReloadKey { get; init; }

    internal ArtworkPage ToArtworkPage() => new(Display.ToFileSource(), Original?.ToFileSource());
}
