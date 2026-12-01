using System.Text.Json.Serialization;

namespace Emaki.Net.Requests;

internal sealed class ForumLoginRequest(string referer, string userName, string password)
{
    [JsonPropertyName("referer")]
    public string Referer => referer;

    [JsonPropertyName("b")]
    public string B => "";

    [JsonPropertyName("bt")]
    public string Bt => "";

    [JsonPropertyName("UserName")]
    public string UserName => userName;

    [JsonPropertyName("PassWord")]
    public string Password => password;

    [JsonPropertyName("CookieDate")]
    public int CookieDays => 365;
}

internal sealed record CreateSiteProfileRequest(
    [property: JsonPropertyName("profile_name")] string Name,
    [property: JsonPropertyName("profile_set")] int CurrentProfileId)
{
    [JsonPropertyName("profile_action")]
    public string Action => "create";
}

internal sealed class ResetImageQuotaRequest
{
    [JsonPropertyName("reset_imagelimit")]
    public string Action => "Reset Limit";
}
