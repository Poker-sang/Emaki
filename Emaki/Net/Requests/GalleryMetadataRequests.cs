using System.Linq;
using System.Text.Json.Serialization;

namespace Emaki.Net.Requests;

internal sealed class GalleryDataRequest(GalleryId[] ids) : ApiRequest("gdata")
{
    [JsonPropertyName("gidlist")]
    public GalleryLookup[] Galleries { get; } = [.. ids.Select(id => new GalleryLookup(id.Gid, id.Token))];

    [JsonPropertyName("namespace")]
    public int IncludeTagNamespaces => 1;
}

internal sealed class GalleryTokensRequest(GalleryLookup[] pages) : ApiRequest("gtoken")
{
    [JsonPropertyName("pagelist")]
    public GalleryLookup[] Pages { get; } = pages;
}
