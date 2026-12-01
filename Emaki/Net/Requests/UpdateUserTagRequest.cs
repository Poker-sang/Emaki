using System.Globalization;
using System.Text.Json.Serialization;

namespace Emaki.Net.Requests;

internal sealed class UpdateUserTagRequest(GalleryApiSession session, int tagId, UserTagOptions options)
    : AuthenticatedApiRequest("setusertag", session)
{
    [JsonPropertyName("tagid")]
    public int TagId { get; } = tagId;

    [JsonPropertyName("tagcolor")]
    public string Color { get; } = options.Color ?? "";

    [JsonPropertyName("tagwatch")]
    public int Watched { get; } = options.Watched ? 1 : 0;

    [JsonPropertyName("taghide")]
    public int Hidden { get; } = options.Hidden ? 1 : 0;

    [JsonPropertyName("tagweight")]
    public string Weight { get; } = options.Weight.ToString(CultureInfo.InvariantCulture);
}
