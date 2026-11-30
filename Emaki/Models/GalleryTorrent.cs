using System;
using System.Text.Json.Serialization;

namespace Emaki;

/// <summary>
/// A torrent listed in gallery metadata.
/// </summary>
public sealed class GalleryTorrent
{
    [JsonPropertyName("hash")]
    public required string Hash { get; init; }

    [JsonPropertyName("name")]
    public required string Name { get; init; }

    [JsonPropertyName("added")]
    public long Added { get; init; }

    [JsonIgnore]
    public DateTimeOffset AddedDate => DateTimeOffset.FromUnixTimeSeconds(Added);

    [JsonPropertyName("tsize")]
    public ulong TorrentFileSize { get; init; }

    [JsonPropertyName("fsize")]
    public ulong FileSize { get; init; }
}
