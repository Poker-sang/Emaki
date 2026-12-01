using System;
using System.Text.Json.Serialization;

namespace Emaki.Net.Requests;

internal abstract class ApiRequest(string method)
{
    [JsonPropertyName("method")]
    public string Method { get; } = method;
}

internal abstract class AuthenticatedApiRequest : ApiRequest
{
    protected AuthenticatedApiRequest(string method, GalleryApiSession session) : base(method)
    {
        ArgumentNullException.ThrowIfNull(session);
        UserId = session.UserId;
        ApiKey = session.Key;
    }

    [JsonPropertyName("apiuid")]
    public long UserId { get; }

    [JsonPropertyName("apikey")]
    public string ApiKey { get; }
}

internal abstract class GalleryApiRequest : AuthenticatedApiRequest
{
    protected GalleryApiRequest(string method, GalleryId id, GalleryApiSession session) : base(method, session)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(id.Gid);
        Gid = id.Gid;
        Token = id.Token;
    }

    [JsonPropertyName("gid")]
    public long Gid { get; }

    [JsonPropertyName("token")]
    public string Token { get; }
}
