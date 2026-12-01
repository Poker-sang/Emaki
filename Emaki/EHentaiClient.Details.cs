using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using HtmlAgilityPack;

namespace Emaki;

public sealed partial class EHentaiClient
{
    public async Task<GalleryDetails> GetGalleryDetailsAsync(
        GalleryId id,
        bool allComments = false,
        CancellationToken token = default)
    {
        var uri = DetailsUri(id);
        var document = await GetDocumentAsync(allComments ? new Uri(uri, "?hc=1") : uri, token).ConfigureAwait(false);
        var title = SiteText(document.GetElementbyId("gn"))
            ?? throw new InvalidDataException("The response did not contain a gallery title.");
        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in document.GetElementbyId("gdd")?.Descendants("tr") ?? [])
        {
            var cells = row.Elements("td").ToArray();
            if (cells.Length == 2 && SiteText(cells[0]) is { } label)
                properties[label.TrimEnd(':')] = SiteText(cells[1]) ?? "";
        }
        var tags = document.GetElementbyId("taglist")?.Descendants("div")
            .Where(node => node.Id.StartsWith("td_", StringComparison.Ordinal))
            .Select(ParseDetailTag).ToArray() ?? [];
        var comments = document.GetElementbyId("cdiv")?.Elements("div")
            .Where(node => node.HasClass("c1")).Select(ParseComment).ToArray() ?? [];
        var parent = document.GetElementbyId("gdd")?.Descendants("a")
            .Select(node => ParseLinkedGallery(uri, node))
            .FirstOrDefault(link => link.HasValue);
        var newer = new List<GalleryVersion>();
        foreach (var anchor in document.GetElementbyId("gnd")?.Descendants("a") ?? [])
        {
            if (ParseLinkedGallery(uri, anchor) is not { } version)
                continue;
            var date = VersionTimestamp().Match(SiteText(anchor.NextSibling) ?? "");
            newer.Add(new GalleryVersion(
                version,
                SiteText(anchor) ?? "",
                DateTime.TryParseExact(date.Groups[1].Value, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var added)
                    ? added
                    : null));
        }
        return new GalleryDetails(
            id,
            title,
            SiteText(document.GetElementbyId("gj")),
            SiteText(document.GetElementbyId("gdn")),
            properties,
            ParseSiteNumber(SiteText(document.GetElementbyId("rating_count"))),
            SiteText(document.GetElementbyId("rating_label")),
            tags,
            comments,
            ReadGalleryPopup(document, uri, "/archiver.php"),
            ReadGalleryPopup(document, uri, "/gallerytorrents.php"),
            GalleryApiSession.Parse(document))
        {
            Category = SiteText(document.GetElementbyId("gdc")),
            Parent = parent,
            NewerVersions = newer,
            FavoriteCount = SiteText(document.GetElementbyId("favcount")) switch
            {
                "Never" => 0,
                "Once" => 1,
                { } label => ParseSiteNumber(label.Split(' ')[0]),
                _ => null
            }
        };
    }

    /// <summary>
    /// Rates a gallery in half-star units from 1 to 10 and returns the site's updated rating.
    /// </summary>
    public async Task<GalleryRating> RateGalleryAsync(
        GalleryId id,
        GalleryApiSession session,
        int halfStars,
        CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(halfStars, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(halfStars, 10);
        var payload = GalleryMutation("rategallery", id, session);
        payload["rating"] = halfStars;
        using var result = await PostApiAsync(payload, token).ConfigureAwait(false);
        var root = result.RootElement;
        ThrowOnApiError(root);
        return new GalleryRating(
            ReadApiNumber(root, "rating_usr"),
            ReadApiInteger(root, "rating_cnt"),
            ReadApiNumber(root, "rating_avg"));
    }

    public async Task VoteTagAsync(
        GalleryId id,
        GalleryApiSession session,
        string tag,
        bool upvote,
        CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        var payload = GalleryMutation("taggallery", id, session);
        payload["tags"] = tag;
        payload["vote"] = upvote ? 1 : -1;
        using var result = await PostApiAsync(payload, token).ConfigureAwait(false);
        ThrowOnApiError(result.RootElement);
    }

    public async Task<int> VoteCommentAsync(
        GalleryId id,
        GalleryApiSession session,
        long commentId,
        bool upvote,
        CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(commentId);
        var payload = GalleryMutation("votecomment", id, session);
        payload["comment_id"] = commentId;
        payload["comment_vote"] = upvote ? 1 : -1;
        using var result = await PostApiAsync(payload, token).ConfigureAwait(false);
        ThrowOnApiError(result.RootElement);
        return ReadApiInteger(result.RootElement, "comment_score");
    }

    public async Task<IReadOnlyList<GalleryTagSuggestion>> SuggestTagsAsync(string text, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        var payload = new JsonObject
        {
            ["method"] = "tagsuggest",
            ["text"] = text
        };
        using var result = await PostApiAsync(payload, token).ConfigureAwait(false);
        var root = result.RootElement;
        ThrowOnApiError(root);
        if (!root.TryGetProperty("tags", out var tags))
            throw new InvalidDataException("The tag suggestions response did not contain its tags.");
        if (tags.ValueKind is JsonValueKind.Array && tags.GetArrayLength() is 0)
            return [];
        if (tags.ValueKind is not JsonValueKind.Object)
            throw new InvalidDataException("Invalid tag suggestions.");
        return tags.EnumerateObject()
            .Select(pair => new GalleryTagSuggestion(
                pair.Value.GetProperty("ns").GetString() ?? "",
                pair.Value.GetProperty("tn").GetString() ?? throw new InvalidDataException("Missing suggested tag name.")))
            .ToArray();
    }

    /// <summary>
    /// Submits a comment and reads back the gallery's full comment list.
    /// </summary>
    public Task<IReadOnlyList<GalleryComment>> PostCommentAsync(
        GalleryId id,
        string text,
        CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        var fields = new Dictionary<string, string>
        {
            ["commenttext_new"] = text
        };
        return WriteCommentAsync(id, fields, token);
    }

    public Task<IReadOnlyList<GalleryComment>> EditCommentAsync(
        GalleryId id,
        long commentId,
        string text,
        CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(commentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        return WriteCommentAsync(id, new()
        {
            ["edit_comment"] = commentId.ToString(CultureInfo.InvariantCulture),
            ["commenttext_edit"] = text
        }, token);
    }

    private async Task<IReadOnlyList<GalleryComment>> WriteCommentAsync(
        GalleryId id,
        Dictionary<string, string> fields,
        CancellationToken token)
    {
        var response = await PostSiteFormAsync(DetailsUri(id), fields, token).ConfigureAwait(false);
        if (response.DocumentNode.Descendants("p").FirstOrDefault(p => p.HasClass("br")) is { } error && SiteText(error) is { } message)
            throw new InvalidDataException(message);
        return (await GetGalleryDetailsAsync(id, true, token).ConfigureAwait(false)).Comments;
    }

    private static Uri DetailsUri(GalleryId id)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(id.Gid);
        return new Uri(GalleryBaseUri, $"g/{id}/");
    }

    private static JsonObject GalleryMutation(string method, GalleryId id, GalleryApiSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(id.Gid);
        var payload = session.CreateRequest(method);
        payload["gid"] = id.Gid;
        payload["token"] = id.Token;
        return payload;
    }

    private static double ReadApiNumber(JsonElement item, string key) =>
        item.TryGetProperty(key, out var value) && double.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
        && double.IsFinite(number) ? number : throw new InvalidDataException($"Invalid {key} in the API response.");

    private static int ReadApiInteger(JsonElement item, string key) =>
        item.TryGetProperty(key, out var value) && ParseSiteNumber(value.ToString()) is { } number
            ? number : throw new InvalidDataException($"Invalid {key} in the API response.");

    private static int? ParseSiteNumber(string? text) =>
        int.TryParse(text, NumberStyles.Integer | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var number) ? number : null;

    private static string? SiteText(HtmlNode? node) =>
        node is not null && HtmlEntity.DeEntitize(node.InnerText).Replace('\u00a0', ' ').Trim() is { Length: > 0 } text ? text : null;

    private static GalleryId? ParseLinkedGallery(Uri page, HtmlNode link) =>
        ReadMediaUri(page, link, "href") is { } uri && GalleryId.TryParse(uri.AbsoluteUri, out var id) ? id : null;

    private static GalleryDetailTag ParseDetailTag(HtmlNode tag)
    {
        var name = tag.Id[3..].Replace('_', ' ').Split(':', 2);
        var anchor = tag.Descendants("a").FirstOrDefault();
        var confidence = tag.GetAttributeValue("class", "") switch
        {
            "gtl" => GalleryTagConfidence.Tentative,
            "gtw" => GalleryTagConfidence.Incorrect,
            _ => GalleryTagConfidence.Confirmed
        };
        var vote = anchor?.GetAttributeValue("class", "") switch
        {
            "tup" => 1,
            "tdn" => -1,
            _ => 0
        };
        return new GalleryDetailTag(name.Length == 2 ? name[0] : "", name[^1], confidence, vote);
    }

    private static GalleryComment ParseComment(HtmlNode comment)
    {
        HtmlNode? Part(string name) => comment.Descendants().FirstOrDefault(node => node.HasClass(name));
        var body = Part("c6");
        if (body is null || !body.Id.StartsWith("comment_", StringComparison.Ordinal)
            || !long.TryParse(body.Id.AsSpan(8), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            throw new InvalidDataException("Missing gallery comment identifier.");
        var header = Part("c3");
        var author = header?.Descendants("a").FirstOrDefault(a => SiteText(a) is not null);
        var profile = header?.Descendants("a").Select(a => a.GetAttributeValue("href", ""))
            .Select(link => CommentUserId().Match(link)).FirstOrDefault(match => match.Success);
        var controls = Part("c4")?.Descendants("a").ToArray() ?? [];
        var selected = controls.FirstOrDefault(a => a.GetAttributeValue("style", "").Replace(" ", "")
            .Contains("color:blue", StringComparison.OrdinalIgnoreCase));
        var vote = selected is null ? 0 : Array.IndexOf(controls, selected) switch
        {
            0 => 1,
            _ => -1
        };
        return new GalleryComment(
            id,
            SiteText(author),
            long.TryParse(profile?.Groups[1].Value, out var uid) ? uid : null,
            ReadCommentDate(SiteText(header)),
            ReadCommentDate(SiteText(Part("c8"))),
            ParseSiteNumber(SiteText(Part("c5")?.Descendants("span").FirstOrDefault())),
            controls.Any(a => SiteText(a) is "Edit"),
            vote,
            SiteText(body) ?? "",
            body.InnerHtml);
    }

    private static DateTime? ReadCommentDate(string? text) =>
        text is not null && CommentTimestamp().Match(text) is { Success: true } match &&
        DateTime.TryParseExact(match.Value, "d MMMM yyyy, HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private static Uri? ReadGalleryPopup(HtmlDocument document, Uri gallery, string expectedPath)
    {
        foreach (var anchor in document.GetElementbyId("gd5")?.Descendants("a") ?? [])
        {
            var candidates = PopupUrl().Matches(anchor.GetAttributeValue("onclick", "")).Select(m => m.Groups[1].Value)
                .Prepend(anchor.GetAttributeValue("href", ""));
            foreach (var candidate in candidates)
                if (Uri.TryCreate(gallery, HtmlEntity.DeEntitize(candidate), out var uri)
                    && GalleryId.IsGalleryHost(uri) && uri.AbsolutePath == expectedPath)
                    return new Uri(GalleryBaseUri, uri.PathAndQuery);
        }
        return null;
    }

    [GeneratedRegex(@"[?&]showuser=(\d+)")]
    private static partial Regex CommentUserId();

    [GeneratedRegex(@"\b\d{1,2} [A-Za-z]+ \d{4}, \d{2}:\d{2}\b")]
    private static partial Regex CommentTimestamp();

    [GeneratedRegex(@"\badded (\d{4}-\d{2}-\d{2} \d{2}:\d{2})\b")]
    private static partial Regex VersionTimestamp();

    [GeneratedRegex("""['"]([^'"]+)['"]""")]
    private static partial Regex PopupUrl();
}
