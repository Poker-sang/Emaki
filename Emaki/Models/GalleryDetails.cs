using System;
using System.Collections.Generic;

namespace Emaki;

public sealed record GalleryDetails(
    GalleryId Id,
    string Title,
    string? JapaneseTitle,
    string? Uploader,
    IReadOnlyDictionary<string, string> Properties,
    int? RatingCount,
    string? RatingLabel,
    IReadOnlyList<GalleryDetailTag> Tags,
    IReadOnlyList<GalleryComment> Comments,
    Uri? ArchiveUri,
    Uri? TorrentListUri,
    GalleryApiSession? ApiSession)
{
    public string? Category { get; init; }

    public int? FavoriteCount { get; init; }

    public GalleryId? Parent { get; init; }

    public IReadOnlyList<GalleryVersion> NewerVersions { get; init; } = [];
}

public sealed record GalleryVersion(
    GalleryId Id,
    string Title,
    DateTime? Added);

public sealed record GalleryDetailTag(
    string Namespace,
    string Name,
    GalleryTagConfidence Confidence,
    int UserVote);

public enum GalleryTagConfidence
{
    Confirmed,
    Tentative,
    Incorrect
}

public sealed record GalleryComment(
    long Id,
    string? Author,
    long? AuthorId,
    DateTime? Posted,
    DateTime? LastEdited,
    int? Score,
    bool CanEdit,
    int UserVote,
    string Text,
    string Html);

public sealed record GalleryRating(
    double UserRating,
    int VoteCount,
    double Average);

public sealed record GalleryTagSuggestion(string Namespace, string Name);
