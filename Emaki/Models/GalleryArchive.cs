using System;
using System.Collections.Generic;

namespace Emaki;

public sealed record GalleryTorrentListing(
    string Name,
    Uri DownloadUri,
    Uri? MagnetUri,
    string? Posted,
    string? Size,
    string? Uploader,
    int? Seeds,
    int? Peers,
    int? Downloads,
    bool Outdated);

public enum GalleryArchiveFormat
{
    Original,
    Resampled
}

public enum GalleryArchiveStatus
{
    Offers,
    Preparing,
    Ready
}

public sealed record GalleryArchiveOption(
    GalleryArchiveFormat Format,
    string? Size,
    string? Cost,
    string ButtonText,
    bool Available);

public sealed record HathArchiveOption(
    string Description,
    string? Resolution,
    string? Size,
    string? Cost);

public sealed record GalleryArchive(
    Uri ArchiveUri,
    GalleryArchiveStatus Status,
    long? GalleryPoints,
    long? Credits,
    IReadOnlyList<GalleryArchiveOption> Options,
    IReadOnlyList<HathArchiveOption> HathOptions,
    Uri? ContinueUri);
