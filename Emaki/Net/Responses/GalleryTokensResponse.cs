using System.IO;
using System.Text.Json.Serialization;

namespace Emaki.Net.Responses;

internal sealed class GalleryTokensResponse : ApiResponse
{
    [JsonPropertyName("tokenlist")]
    public GalleryTokenEntry?[]? Entries { get; init; }
}

internal sealed class GalleryTokenEntry : ApiResponse
{
    [JsonPropertyName("gid")]
    public long? Gid { get; init; }

    [JsonPropertyName("token")]
    public string? Token { get; init; }

    internal GalleryId GetGalleryId()
    {
        ThrowIfError(Gid);
        if (Gid is not > 0 || Token is null || !GalleryId.IsValidToken(Token))
            throw new InvalidDataException("The gallery token response was invalid.");
        return new GalleryId(Gid.Value, Token);
    }
}
