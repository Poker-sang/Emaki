using System.Text.Json.Serialization;

namespace Emaki.Net.Requests;

internal sealed class UpdateTagSetRequest(string name, bool enabled, string? color)
{
    [JsonPropertyName("tagset_action")]
    public string Action => "update";

    [JsonPropertyName("tagset_name")]
    public string Name => name;

    [JsonPropertyName("tagset_enable")]
    public string? Enable => enabled ? "on" : null;

    [JsonPropertyName("tagset_color")]
    public string Color => color ?? "";
}

internal abstract class UserTagFormRequest(string name, string? color, int weight)
{
    [JsonPropertyName("usertag_action")]
    public abstract string Action { get; }

    [JsonPropertyName("usertag_target")]
    public int Target => 0;

    [JsonPropertyName("tagname_new")]
    public string Name => name;

    [JsonPropertyName("tagcolor_new")]
    public string Color => color ?? "";

    [JsonPropertyName("tagweight_new")]
    public int Weight => weight;
}

internal sealed class AddUserTagRequest(string name, UserTagOptions options)
    : UserTagFormRequest(name, options.Color, options.Weight)
{
    [JsonPropertyName("usertag_action")]
    public override string Action => "add";

    [JsonPropertyName("tagwatch_new")]
    public string? Watch => options.Watched ? "on" : null;

    [JsonPropertyName("taghide_new")]
    public string? Hide => options.Hidden ? "on" : null;
}

internal sealed class RemoveUserTagRequest(int tagId) : UserTagFormRequest("", null, 10)
{
    [JsonPropertyName("usertag_action")]
    public override string Action => "mass";

    [JsonPropertyName("modify_usertags[]")]
    public int TagId => tagId;
}
