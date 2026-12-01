using System.Globalization;
using System.Text.RegularExpressions;
using HtmlAgilityPack;

namespace Emaki;

/// <summary>
/// Credentials supplied by the signed-in site's gallery or tag-management page.
/// </summary>
public sealed partial class GalleryApiSession
{
    private GalleryApiSession(long userId, string key, GallerySite site) => (UserId, Key, Site) = (userId, key, site);

    public long UserId { get; }
    public GallerySite Site { get; }

    internal string Key { get; }

    internal static GalleryApiSession? Parse(HtmlDocument document, long fallbackUserId = 0, GallerySite site = GallerySite.EHentai)
    {
        var userId = fallbackUserId;
        string? key = null;
        foreach (var script in document.DocumentNode.Descendants("script"))
        {
            var source = script.InnerText;
            if (UserIdAssignment.Match(source) is { Success: true } user)
                _ = long.TryParse(user.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out userId);
            if (KeyAssignment.Match(source) is { Success: true } credential)
                key = credential.Groups[1].Value;
        }
        return userId > 0 && key is not null ? new(userId, key, site) : null;
    }

    [GeneratedRegex("""\bapiuid\s*=\s*['"]?(\d+)\b""")]
    private static partial Regex UserIdAssignment { get; }

    [GeneratedRegex("""\bapikey\s*=\s*['"]([a-zA-Z0-9_-]+)['"]""")]
    private static partial Regex KeyAssignment { get; }
}
