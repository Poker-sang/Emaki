using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using HtmlAgilityPack;

namespace Emaki;

/// <summary>
/// Credentials supplied by the signed-in site's gallery or tag-management page.
/// </summary>
public sealed partial class GalleryApiSession
{
    private readonly string _key;

    private GalleryApiSession(long userId, string key) => (UserId, _key) = (userId, key);

    public long UserId { get; }

    internal static GalleryApiSession? Parse(HtmlDocument document, long fallbackUserId = 0)
    {
        var userId = fallbackUserId;
        string? key = null;
        foreach (var script in document.DocumentNode.Descendants("script"))
        {
            var source = script.InnerText;
            if (UserIdAssignment().Match(source) is { Success: true } user)
                _ = long.TryParse(user.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out userId);
            if (KeyAssignment().Match(source) is { Success: true } credential)
                key = credential.Groups[1].Value;
        }
        return userId > 0 && key is not null ? new(userId, key) : null;
    }

    internal JsonObject CreateRequest(string method) => new()
    {
        ["method"] = method,
        ["apiuid"] = UserId,
        ["apikey"] = _key
    };

    [GeneratedRegex("""\bapiuid\s*=\s*['"]?(\d+)\b""")]
    private static partial Regex UserIdAssignment();

    [GeneratedRegex("""\bapikey\s*=\s*['"]([a-zA-Z0-9_-]+)['"]""")]
    private static partial Regex KeyAssignment();
}
