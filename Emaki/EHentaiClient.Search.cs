using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Emaki.Net;
using Emaki.Net.Requests;
using HtmlAgilityPack;

namespace Emaki;

public sealed partial class EHentaiClient
{
    /// <summary>
    /// Searches galleries in site order, fetching each result page as it is enumerated.
    /// </summary>
    public IAsyncEnumerable<Gallery> SearchAsync(string keyword, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(keyword);
        return SearchAsync(new GallerySearchOptions { Keyword = keyword }, token);
    }

    /// <summary>
    /// Enumerates the selected gallery list from its initial cursor, omitting duplicate galleries.
    /// </summary>
    public async IAsyncEnumerable<Gallery> SearchAsync(
        GallerySearchOptions options,
        [EnumeratorCancellation] CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var visited = new HashSet<Uri>();
        var seen = new HashSet<GalleryId>();
        for (Uri? uri = options.GetPageUri(Site); uri is not null && visited.Add(uri);)
        {
            token.ThrowIfCancellationRequested();
            var document = await GetDocumentAsync(uri, token).ConfigureAwait(false);
            var page = await ReadSearchPageAsync(document, uri, seen, token).ConfigureAwait(false);
            foreach (var gallery in page.Galleries)
            {
                token.ThrowIfCancellationRequested();
                yield return gallery;
            }
            uri = page.NextPage;
        }
    }

    /// <summary>
    /// Gets one result page, including its previous and next links.
    /// </summary>
    public Task<GallerySearchPage> SearchPageAsync(GallerySearchOptions options, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        return SearchPageAsync(options.GetPageUri(Site), token);
    }

    /// <summary>
    /// Loads a site gallery-list URL, including a navigation link from a previous result.
    /// </summary>
    public async Task<GallerySearchPage> SearchPageAsync(Uri uri, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!IsSearchPageUri(uri))
            throw new ArgumentException("Expected an E-Hentai gallery list URL.", nameof(uri));
        var document = await GetDocumentAsync(uri, token).ConfigureAwait(false);
        return await ReadSearchPageAsync(document, uri, new HashSet<GalleryId>(), token).ConfigureAwait(false);
    }

    /// <summary>
    /// Gets a zero-based page of the site's daily, monthly, yearly or all-time gallery ranking.
    /// </summary>
    public Task<GallerySearchPage> GetRanklistAsync(GalleryRankPeriod period, int page = 0, CancellationToken token = default)
    {
        if (!Enum.IsDefined(period))
            throw new ArgumentOutOfRangeException(nameof(period));
        ArgumentOutOfRangeException.ThrowIfNegative(page);
        var uri = RequestEncoding.Query(
            new Uri(GalleryBaseUri, "toplist.php"),
            new RankingQuery((int) period, page),
            EmakiJsonSerializerContext.Default.RankingQuery);
        return SearchPageAsync(uri, token);
    }

    /// <summary>
    /// Finds galleries containing the file hash supplied by an E-Hentai reader page.
    /// </summary>
    public Task<GallerySearchPage> LookupImageAsync(string imageHash, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(imageHash);
        if (imageHash.Length is not 40 || !imageHash.All(char.IsAsciiHexDigit))
            throw new ArgumentException("Expected a hexadecimal SHA-1 image hash.", nameof(imageHash));
        var uri = RequestEncoding.Query(
            GallerySites.BaseUri(Site),
            new HashSearchQuery(imageHash),
            EmakiJsonSerializerContext.Default.HashSearchQuery);
        return SearchPageAsync(uri, token);
    }

    /// <summary>
    /// Uploads an image for a reverse search and returns its first gallery result page.
    /// </summary>
    public async Task<GallerySearchPage> LookupImageAsync(
        ReadOnlyMemory<byte> image,
        string fileName,
        bool similar = true,
        bool includeExpunged = true,
        CancellationToken token = default)
    {
        if (image.IsEmpty)
            throw new ArgumentException("An image is required.", nameof(image));
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        if (fileName.IndexOfAny(['/', '\\', '\r', '\n', '"']) >= 0)
            throw new ArgumentException("Expected a file name without a path.", nameof(fileName));
        var site = Site;
        var origin = GallerySites.BaseUri(site);
        var uploadUri = site switch
        {
            GallerySite.EHentai => new Uri("https://upld.e-hentai.org/image_lookup.php"),
            GallerySite.ExHentai => new Uri(origin, "upld/image_lookup.php"),
            _ => throw new ArgumentOutOfRangeException(nameof(Site))
        };
        var request = new ImageLookupRequest(image, fileName, similar, includeExpunged);
        using var content = request.ToContent();

        using var response = await _apiClient.PostAsync(uploadUri, content, token).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Found or HttpStatusCode.SeeOther)
        {
            if (response.Headers.Location is not { } target || !Uri.TryCreate(uploadUri, target, out var redirect)
                || !IsSearchPageUri(redirect) || redirect.IdnHost != origin.IdnHost)
                throw new InvalidDataException("Image lookup returned an invalid redirect.");
            return await SearchPageAsync(redirect, token).ConfigureAwait(false);
        }
        _ = response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri is not { } resultUri || !IsSearchPageUri(resultUri)
            || resultUri.IdnHost != origin.IdnHost)
            throw new InvalidDataException("Image lookup did not return a gallery search page.");
        var document = await ReadSiteDocumentAsync(response, token).ConfigureAwait(false);
        return await ReadSearchPageAsync(document, resultUri, new HashSet<GalleryId>(), token).ConfigureAwait(false);
    }

    private static bool IsSearchPageUri(Uri uri) => GallerySites.TryGetSite(uri, out var site) && uri.Scheme == Uri.UriSchemeHttps
        && (uri.AbsolutePath is "/" or "/popular" or "/watched" or "/favorites.php"
            || site is GallerySite.EHentai && uri.AbsolutePath is "/toplist.php");

    private async Task<GallerySearchPage> ReadSearchPageAsync(
        HtmlDocument document,
        Uri pageUri,
        HashSet<GalleryId> seen,
        CancellationToken token)
    {
        var root = document.DocumentNode;
        var results = root.Descendants().FirstOrDefault(node => node.HasClass("itg"));
        if (results is null)
        {
            var text = HtmlEntity.DeEntitize(root.InnerText);
            if (!text.Contains("No hits found", StringComparison.OrdinalIgnoreCase)
                && !text.Contains("No unfiltered results", StringComparison.OrdinalIgnoreCase)
                && !text.Contains("You do not have any favorites", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("E-Hentai did not return a gallery search page.");
        }

        var ids = new List<GalleryId>();
        foreach (var link in results?.Descendants("a") ?? [])
        {
            var href = HtmlEntity.DeEntitize(link.GetAttributeValue("href", ""));
            if (Uri.TryCreate(pageUri, href, out var uri)
                && GalleryId.TryParse(uri.AbsoluteUri, out var id) && seen.Add(id))
                ids.Add(id);
        }

        var prev = document.GetElementbyId("uprev");
        var next = document.GetElementbyId("unext");
        if (pageUri.AbsolutePath is "/toplist.php")
        {
            var row = root.Descendants().FirstOrDefault(node => node.HasClass("ptt"))?.Descendants("tr").FirstOrDefault();
            prev = row?.Elements("td").FirstOrDefault()?.Descendants("a").FirstOrDefault();
            next = row?.Elements("td").LastOrDefault()?.Descendants("a").FirstOrDefault();
        }
        var summary = root.Descendants().FirstOrDefault(node => node.HasClass("searchtext"))?.InnerText;
        var galleries = await GetGalleriesAsync(ids, token).ConfigureAwait(false);
        return new GallerySearchPage(
            galleries,
            Link(prev),
            Link(next),
            summary is null ? null : HtmlEntity.DeEntitize(summary).Trim(),
            ReadFavoriteSort(document));

        Uri? Link(HtmlNode? anchor)
        {
            var href = anchor?.GetAttributeValue("href", "");
            return !string.IsNullOrWhiteSpace(href)
                && Uri.TryCreate(pageUri, HtmlEntity.DeEntitize(href), out var uri)
                && IsSearchPageUri(uri) && pageUri.IdnHost == uri.IdnHost && pageUri.AbsolutePath == uri.AbsolutePath ? uri : null;
        }
    }
}
