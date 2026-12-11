using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.ExceptionServices;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Emaki.Net;
using Emaki.Net.Requests;
using HtmlAgilityPack;

namespace Emaki;

public sealed partial class EHentaiClient
{
    public Task<GalleryDetails> GetGalleryDetailsAsync(
        Gallery gallery,
        bool allComments = false,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(gallery);
        return GetGalleryDetailsAsync(new GalleryId(gallery.Gid, gallery.GalleryToken, gallery.Site), allComments, token);
    }

    public async Task<GalleryDetails> GetGalleryDetailsAsync(
        GalleryId id,
        bool allComments = false,
        CancellationToken token = default)
    {
        var (resolved, document) = await GetRoutedGalleryDocumentAsync(id, allComments, CanTryBothSites(id.Site), token).ConfigureAwait(false);
        return ParseGalleryDetails(resolved, document);
    }

    private bool CanTryBothSites(GallerySite site) =>
        site is GallerySite.ExHentai ? Configuration.PreferEHentai : CanUseExHentai;

    private async Task<(GalleryId Id, HtmlDocument Document)> GetRoutedGalleryDocumentAsync(
        GalleryId id,
        bool allComments,
        bool useFallback,
        CancellationToken token)
    {
        if (!useFallback)
            return (id, await GetGalleryDocumentAsync(id, allComments, token).ConfigureAwait(false));

        var first = new GalleryId(id.Gid, id.Token, GallerySite.EHentai);
        try
        {
            return (first, await GetGalleryDocumentAsync(first, allComments, token).ConfigureAwait(false));
        }
        catch (HttpRequestException firstError) when (GalleryIsMissing(firstError))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var second = new GalleryId(id.Gid, id.Token, GallerySite.ExHentai);
                return (second, await GetGalleryDocumentAsync(second, allComments, token).ConfigureAwait(false));
            }
            catch (HttpRequestException secondError) when (GalleryIsMissing(secondError))
            {
                token.ThrowIfCancellationRequested();
                ExceptionDispatchInfo.Throw(firstError);
                throw;
            }
        }
    }

    private static bool GalleryIsMissing(HttpRequestException error) =>
        error.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone;

    private async Task<HtmlDocument> GetGalleryDocumentAsync(
        GalleryId id,
        bool allComments,
        CancellationToken token)
    {
        var uri = DetailsUri(id);
        var detailsUri = RequestEncoding.Query(
            uri,
            new GalleryDetailsQuery(ShowAllComments: allComments ? 1 : null),
            EmakiJsonSerializerContext.Default.GalleryDetailsQuery);
        using var response = await _apiClient.GetAsync(detailsUri, token).ConfigureAwait(false);
        var document = await ReadSiteDocumentAsync(response, token).ConfigureAwait(false);
        if (response.RequestMessage?.RequestUri is { } location
            && (!GalleryId.TryParse(location.AbsoluteUri, out var actual) || actual != id))
            throw new InvalidDataException("The response did not come from the requested gallery.");
        if (document.GetElementbyId("gn") is null && document.GetElementbyId("gdt") is null)
        {
            var message = document.DocumentNode.Descendants("div")
                .Where(node => node.HasClass("d"))
                .SelectMany(node => node.Elements("p"))
                .Select(SiteText)
                .FirstOrDefault(text => text?.StartsWith("This gallery is unavailable", StringComparison.OrdinalIgnoreCase) is true
                    || text?.StartsWith("This gallery has been removed", StringComparison.OrdinalIgnoreCase) is true
                    || text?.StartsWith("This gallery has been deleted", StringComparison.OrdinalIgnoreCase) is true);
            if (message is not null)
                throw new HttpRequestException(message, null, HttpStatusCode.NotFound);
        }
        return document;
    }

    private static GalleryDetails ParseGalleryDetails(GalleryId id, HtmlDocument document)
    {
        var uri = DetailsUri(id);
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
            .Where(node => node.Id?.StartsWith("td_", StringComparison.Ordinal) is true)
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
            var date = VersionTimestamp.Match(SiteText(anchor.NextSibling) ?? "");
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
            GalleryApiSession.Parse(document, site: id.Site))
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
        EnsureGallerySession(id, session);
        var request = new RateGalleryRequest(id, session, halfStars);
        var result = await PostApiAsync(
            request,
            EmakiJsonSerializerContext.Default.RateGalleryRequest,
            EmakiJsonSerializerContext.Default.RateGalleryResponse,
            token, site: id.Site).ConfigureAwait(false);
        return result.GetRating();
    }

    public async Task VoteTagAsync(
        GalleryId id,
        GalleryApiSession session,
        string tag,
        bool upvote,
        CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        EnsureGallerySession(id, session);
        var request = new VoteTagRequest(id, session, tag, upvote);
        _ = await PostApiAsync(
            request,
            EmakiJsonSerializerContext.Default.VoteTagRequest,
            EmakiJsonSerializerContext.Default.ApiResponse,
            token, site: id.Site).ConfigureAwait(false);
    }

    public async Task<int> VoteCommentAsync(
        GalleryId id,
        GalleryApiSession session,
        long commentId,
        bool upvote,
        CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(commentId);
        EnsureGallerySession(id, session);
        var request = new VoteCommentRequest(id, session, commentId, upvote);
        var result = await PostApiAsync(
            request,
            EmakiJsonSerializerContext.Default.VoteCommentRequest,
            EmakiJsonSerializerContext.Default.VoteCommentResponse,
            token, site: id.Site).ConfigureAwait(false);
        return result.Score ?? throw new InvalidDataException("Invalid comment_score in the API response.");
    }

    public async Task<IReadOnlyList<GalleryTagSuggestion>> SuggestTagsAsync(string text, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        var request = new SuggestTagsRequest(text);
        var result = await PostApiAsync(
            request,
            EmakiJsonSerializerContext.Default.SuggestTagsRequest,
            EmakiJsonSerializerContext.Default.SuggestTagsResponse,
            token, site: Site).ConfigureAwait(false);
        var tags = result.Tags ?? throw new InvalidDataException("The tag suggestions response did not contain its tags.");
        return tags.Values.Select(tag => tag is { Name: { } name }
            ? new GalleryTagSuggestion(tag.Namespace ?? "", name)
            : throw new InvalidDataException("Missing suggested tag name.")).ToArray();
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
        return WriteCommentAsync(id, new AddGalleryCommentRequest(text), EmakiJsonSerializerContext.Default.AddGalleryCommentRequest, token);
    }

    public Task<IReadOnlyList<GalleryComment>> EditCommentAsync(
        GalleryId id,
        long commentId,
        string text,
        CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(commentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        var request = new EditGalleryCommentRequest(commentId, text);
        return WriteCommentAsync(id, request, EmakiJsonSerializerContext.Default.EditGalleryCommentRequest, token);
    }

    private async Task<IReadOnlyList<GalleryComment>> WriteCommentAsync<T>(
        GalleryId id,
        T request,
        JsonTypeInfo<T> typeInfo,
        CancellationToken token)
    {
        var response = await PostSiteFormAsync(DetailsUri(id), request, typeInfo, token).ConfigureAwait(false);
        if (response.DocumentNode.Descendants("p").FirstOrDefault(p => p.HasClass("br")) is { } error && SiteText(error) is { } message)
            throw new InvalidDataException(message);
        var document = await GetGalleryDocumentAsync(id, true, token).ConfigureAwait(false);
        return ParseGalleryDetails(id, document).Comments;
    }

    private static void EnsureGallerySession(GalleryId id, GalleryApiSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.Site != id.Site)
            throw new ArgumentException("Use an API session issued by the gallery's site.", nameof(session));
    }

    private static Uri DetailsUri(GalleryId id)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(id.Gid);
        return id.WebsiteUri;
    }

    private static int? ParseSiteNumber(string? text) =>
        int.TryParse(text, NumberStyles.Integer | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var number) ? number : null;

    private static string? SiteText(HtmlNode? node) =>
        node is not null && HtmlEntity.DeEntitize(node.InnerText).Replace('\u00a0', ' ').Trim() is { Length: > 0 } text ? text : null;

    private static GalleryId? ParseLinkedGallery(Uri page, HtmlNode link) =>
        ReadMediaUri(page, link, "href") is { } uri && GalleryId.TryParse(uri.AbsoluteUri, out var id) ? id : null;

    private static GalleryDetailTag ParseDetailTag(HtmlNode tag)
    {
        var name = tag.Id![3..].Replace('_', ' ').Split(':', 2);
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
        if (body?.Id?.StartsWith("comment_", StringComparison.Ordinal) is not true
            || !long.TryParse(body.Id.AsSpan(8), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            throw new InvalidDataException("Missing gallery comment identifier.");
        var header = Part("c3");
        var author = header?.Descendants("a").FirstOrDefault(a => SiteText(a) is not null);
        var profile = header?.Descendants("a").Select(a => a.GetAttributeValue("href", ""))
            .Select(link => CommentUserId.Match(link)).FirstOrDefault(match => match.Success);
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
        text is not null && CommentTimestamp.Match(text) is { Success: true } match &&
        DateTime.TryParseExact(match.Value, "d MMMM yyyy, HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private static Uri? ReadGalleryPopup(HtmlDocument document, Uri gallery, string expectedPath)
    {
        foreach (var anchor in document.GetElementbyId("gd5")?.Descendants("a") ?? [])
        {
            var candidates = PopupUrl.Matches(anchor.GetAttributeValue("onclick", "")).Select(m => m.Groups[1].Value)
                .Prepend(anchor.GetAttributeValue("href", ""));
            foreach (var candidate in candidates)
                if (Uri.TryCreate(gallery, HtmlEntity.DeEntitize(candidate), out var uri)
                    && GalleryId.IsGalleryHost(uri) && uri.IdnHost == gallery.IdnHost && uri.AbsolutePath == expectedPath)
                    return new Uri(gallery, uri.PathAndQuery);
        }
        return null;
    }

    [GeneratedRegex(@"[?&]showuser=(\d+)")]
    private static partial Regex CommentUserId { get; }

    [GeneratedRegex(@"\b\d{1,2} [A-Za-z]+ \d{4}, \d{2}:\d{2}\b")]
    private static partial Regex CommentTimestamp { get; }

    [GeneratedRegex(@"\badded (\d{4}-\d{2}-\d{2} \d{2}:\d{2})\b")]
    private static partial Regex VersionTimestamp { get; }

    [GeneratedRegex("""['"]([^'"]+)['"]""")]
    private static partial Regex PopupUrl { get; }
}
