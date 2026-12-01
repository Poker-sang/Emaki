using System;
using Misaki;

namespace Emaki;

/// <summary>
/// A file offered by an E-Hentai reader page.
/// </summary>
public sealed class ReaderImage
{
    internal GallerySite? Site { get; init; }

    public required Uri Uri { get; init; }

    public string? FileName { get; init; }

    /// <summary>
    /// Image width in pixels, or -1 when the reader does not report it.
    /// </summary>
    public int Width { get; init; } = -1;

    /// <summary>
    /// Image height in pixels, or -1 when the reader does not report it.
    /// </summary>
    public int Height { get; init; } = -1;

    internal FileSource ToFileSource() => new(new ImageSize(Width, Height), Uri)
    {
        FileName = FileName
    };
}
