using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using Emaki.Net;
using Emaki.Net.Requests;
using HtmlAgilityPack;
using Misaki;

namespace Emaki;

public sealed partial class EHentaiClient
{
    // A session's thumbnail layout can vary. Keep its indexes only while the caller retains the gallery.
    private readonly ConditionalWeakTable<Gallery, GalleryIndex> _galleryIndexes = new();
    private readonly ConcurrentDictionary<(Uri Uri, CancellationToken Token), Lazy<Task<ReaderPage>>> _readerRequests = new();

    private sealed class GalleryIndex
    {
        internal readonly SemaphoreSlim Gate = new(1);
        internal readonly Dictionary<GallerySite, Dictionary<int, GalleryThumbnail[]>> Grids = [];
        // The last successful EH-first route, including an EX fallback for a missing gallery.
        internal GallerySite? EhFirstRoute;
    }

    /// <summary>
    /// Resolves a zero-based page with its directory thumbnail and display image as previews.
    /// The original source follows the client's image settings.
    /// </summary>
    public async ValueTask<ArtworkPage> GetPageAsync(Gallery gallery, int pageIndex, CancellationToken token = default)
    {
        var thumbnail = await GetThumbnailAsync(gallery, pageIndex, token).ConfigureAwait(false);
        var page = await GetReaderPageAsync(thumbnail.ReaderUri, token).ConfigureAwait(false);
        return page.ToArtworkPage(thumbnail, Configuration.UseOriginalImages);
    }

    /// <summary>
    /// Opens a zero-based gallery page and returns the metadata supplied by the E-Hentai reader.
    /// </summary>
    public async Task<ReaderPage> GetReaderPageAsync(Gallery gallery, int pageIndex, CancellationToken token = default)
    {
        var thumbnail = await GetThumbnailAsync(gallery, pageIndex, token).ConfigureAwait(false);
        return await GetReaderPageAsync(thumbnail.ReaderUri, token).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads the thumbnail at a zero-based gallery index.
    /// </summary>
    public async Task<GalleryThumbnail> GetThumbnailAsync(Gallery gallery, int pageIndex, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(gallery);
        ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(pageIndex, gallery.PageCount);
        var (start, thumbnails) = await GetGridAsync(gallery, pageIndex, token).ConfigureAwait(false);
        return thumbnails[pageIndex - start];
    }

    ValueTask<ArtworkPage> IGetArtworkService.GetPageAsync(IPagedArtwork artwork, int pageIndex, CancellationToken token)
    {
        if (artwork is not Gallery gallery)
            throw new ArgumentException("Expected an E-Hentai gallery.", nameof(artwork));

        return GetPageAsync(gallery, pageIndex, token);
    }

    /// <summary>
    /// Enumerates reader links in gallery order, fetching each thumbnail index as needed.
    /// </summary>
    public async IAsyncEnumerable<Uri> GetPageLinksAsync(Gallery gallery, [EnumeratorCancellation] CancellationToken token = default)
    {
        await foreach (var thumbnail in GetThumbnailsAsync(gallery, token).ConfigureAwait(false))
            yield return thumbnail.ReaderUri;
    }

    /// <summary>
    /// Enumerates preview tiles in page order and loads each thumbnail index on demand.
    /// </summary>
    public async IAsyncEnumerable<GalleryThumbnail> GetThumbnailsAsync(Gallery gallery, [EnumeratorCancellation] CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(gallery);
        token.ThrowIfCancellationRequested();
        var pageIndex = 0;
        while (pageIndex < gallery.PageCount)
        {
            var (start, thumbnails) = await GetGridAsync(gallery, pageIndex, token).ConfigureAwait(false);
            for (var offset = pageIndex - start; offset < thumbnails.Length; ++offset)
            {
                token.ThrowIfCancellationRequested();
                ++pageIndex;
                yield return thumbnails[offset];
            }
        }
    }

    private async Task<(int Start, GalleryThumbnail[] Thumbnails)> GetGridAsync(
        Gallery gallery,
        int pageIndex,
        CancellationToken token,
        GallerySite? readerSite = null)
    {
        var index = _galleryIndexes.GetValue(gallery, static _ => new GalleryIndex());
        var site = readerSite ?? gallery.Site;
        await index.Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var useFallback = !readerSite.HasValue && CanTryBothSites(site);
            if (useFallback)
                site = index.EhFirstRoute ?? GallerySite.EHentai;
            if (!index.Grids.TryGetValue(site, out var grids))
            {
                var (id, document) = await GetRoutedGalleryDocumentAsync(
                    new GalleryId(gallery.Gid, gallery.GalleryToken, site), false, useFallback, token).ConfigureAwait(false);
                site = id.Site;
                if (!index.Grids.TryGetValue(site, out grids))
                {
                    grids = new Dictionary<int, GalleryThumbnail[]>
                    {
                        [0] = ReadGrid(document, id.WebsiteUri, gallery, 0, token)
                    };
                    index.Grids.Add(site, grids);
                }
            }
            if (!readerSite.HasValue)
                index.EhFirstRoute = useFallback ? site : null;
            var gridSize = grids[0].Length;
            var grid = pageIndex / gridSize;
            var start = grid * gridSize;
            if (!grids.TryGetValue(grid, out var thumbnails))
            {
                var uri = RequestEncoding.Query(
                    new GalleryId(gallery.Gid, gallery.GalleryToken, site).WebsiteUri,
                    new GalleryDetailsQuery(Page: grid),
                    EmakiJsonSerializerContext.Default.GalleryDetailsQuery);
                var document = await GetDocumentAsync(uri, token).ConfigureAwait(false);
                thumbnails = ReadGrid(document, uri, gallery, start, token);
                if (thumbnails.Length != Math.Min(gridSize, gallery.PageCount - start))
                    throw new InvalidDataException("The thumbnail index returned an incomplete range.");
                grids.Add(grid, thumbnails);
            }
            return (start, thumbnails);
        }
        catch (InvalidDataException)
        {
            // A changed account layout can shift every later index. Measure it again on retry.
            _ = index.Grids.Remove(site);
            if (index.EhFirstRoute == site)
                index.EhFirstRoute = null;
            throw;
        }
        finally
        {
            _ = index.Gate.Release();
        }
    }

    private static GalleryThumbnail[] ReadGrid(HtmlDocument document, Uri uri, Gallery gallery, int start, CancellationToken token)
    {
        var container = document.GetElementbyId("gdt") ?? throw new InvalidDataException("The gallery thumbnail index is missing.");
        var thumbnails = new List<GalleryThumbnail>();
        foreach (var anchor in container.Descendants("a"))
        {
            token.ThrowIfCancellationRequested();
            var href = HtmlEntity.DeEntitize(anchor.GetAttributeValue("href", ""));
            if (!Uri.TryCreate(uri, href, out var link))
                continue;
            var number = ReadPageNumber(gallery, link);
            if (number is 0 || number == start + thumbnails.Count && thumbnails.Count > 0)
                continue;
            if (number != start + thumbnails.Count + 1)
                throw new InvalidDataException($"The thumbnail index is missing gallery page {start + thumbnails.Count + 1}.");
            // A gallery can emit absolute reader links to its mirror. Keep this reading session on its originating site.
            thumbnails.Add(ReadThumbnail(anchor, new Uri(uri, link.PathAndQuery), uri, number));
        }
        if (thumbnails.Count is 0)
            throw new InvalidDataException("The gallery thumbnail index contains no reader links.");
        return [.. thumbnails];
    }

    private static GalleryThumbnail ReadThumbnail(HtmlNode anchor, Uri readerUri, Uri gridUri, int number)
    {
        var image = anchor.Descendants("img").FirstOrDefault();
        // Modern tiles put the background inside the link. Older small thumbnails wrap the link.
        var tile = anchor.SelectSingleNode(".//div[@style]") ?? anchor.ParentNode ?? anchor;
        var style = HtmlEntity.DeEntitize(tile.GetAttributeValue("style", ""));
        var background = ThumbnailBackground.Match(style);
        var spriteUri = background.Success ? ResolveMediaUri(gridUri, background.Groups["url"].Value.Trim()) : null;
        var (width, height) = ReadImageDimensions(image, style);
        Rectangle? crop = null;
        if (spriteUri is not null && width > 0 && height > 0)
        {
            var position = ThumbnailPosition.Match(style, background.Index + background.Length);
            if (position.Success
                && int.TryParse(position.Groups["x"].ValueSpan, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var x)
                && int.TryParse(position.Groups["y"].ValueSpan, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var y)
                && x <= 0 && y <= 0 && -(long) x + width <= int.MaxValue && -(long) y + height <= int.MaxValue)
                crop = new Rectangle(-x, -y, width, height);
        }
        var imageUri = spriteUri;
        if (imageUri is null && image is not null)
            imageUri = ReadMediaUri(gridUri, image, "data-src") ?? ReadMediaUri(gridUri, image, "src");

        var caption = tile.Attributes["title"]?.Value
            ?? image?.Attributes["title"]?.Value
            ?? anchor.Attributes["title"]?.Value
            ?? image?.Attributes["alt"]?.Value;
        var name = caption is null ? null : ThumbnailCaption.Replace(HtmlEntity.DeEntitize(caption).Trim(), "");
        return new GalleryThumbnail
        {
            PageIndex = number - 1,
            ReaderUri = readerUri,
            ImageUri = imageUri,
            UsesSpriteSheet = spriteUri is not null,
            Width = width > 0 ? width : null,
            Height = height > 0 ? height : null,
            Crop = crop,
            UploadFileName = name is null ? null : GetImageFileName(name),
            OriginalImageHash = tile.Attributes["data-orghash"]?.Value
        };
    }

    /// <summary>
    /// Resolves an explicit reader link, including the thumbnail from its site's gallery index.
    /// Use <see cref="GetReaderPageAsync(Uri, CancellationToken)" /> to read only the reader page.
    /// </summary>
    public async Task<ArtworkPage> GetPageAsync(Gallery gallery, Uri pageUri, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(gallery);
        ArgumentNullException.ThrowIfNull(pageUri);
        var link = new Uri(gallery.WebsiteUri, pageUri);
        if (!TryParsePageUri(link, out var site, out var gid, out _, out var number)
            || gid != gallery.Gid || number > gallery.PageCount)
            throw new ArgumentException("The reader link must identify a page of the supplied gallery.", nameof(pageUri));

        var index = number - 1;
        var (start, thumbnails) = await GetGridAsync(gallery, index, token, site).ConfigureAwait(false);
        var page = await GetReaderPageAsync(link, token).ConfigureAwait(false);
        return page.ToArtworkPage(thumbnails[index - start], Configuration.UseOriginalImages);
    }

    /// <summary>
    /// Opens an E-Hentai reader URL without loading the gallery or its thumbnail indexes.
    /// </summary>
    public async Task<ReaderPage> GetReaderPageAsync(Uri pageUri, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(pageUri);
        if (!TryParsePageUri(pageUri, out var site, out var gid, out _, out var pageNumber))
            throw new ArgumentException("Expected an E-Hentai or ExHentai reader page URL.", nameof(pageUri));

        var readerUri = new Uri(GallerySites.BaseUri(site), pageUri.PathAndQuery);
        token.ThrowIfCancellationRequested();
        // Share simultaneous reads with the same cancellation lifetime. Later reads renew expiring image URLs.
        var key = (readerUri, token);
        var request = _readerRequests.GetOrAdd(key, static (k, state) =>
            new(() => state.Client.ReadReaderPageAsync(k.Uri, state.Site, state.Gid, state.PageNumber, k.Token)),
            (Client: this, Site: site, Gid: gid, PageNumber: pageNumber));
        try
        {
            return await request.Value.ConfigureAwait(false);
        }
        finally
        {
            _ = _readerRequests.TryRemove(new KeyValuePair<(Uri, CancellationToken), Lazy<Task<ReaderPage>>>(key, request));
        }
    }

    /// <summary>
    /// Uses the page's reload key to request a different display image server.
    /// </summary>
    public Task<ReaderPage> ReloadReaderPageAsync(ReaderPage page, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (string.IsNullOrEmpty(page.ReloadKey))
            throw new InvalidOperationException("The reader did not offer an alternate image server.");

        var uri = RequestEncoding.Query(
            page.Uri,
            new ReaderReloadQuery(page.ReloadKey),
            EmakiJsonSerializerContext.Default.ReaderReloadQuery);
        return GetReaderPageAsync(uri, token);
    }

    private async Task<ReaderPage> ReadReaderPageAsync(Uri readerUri, GallerySite site, long gid, int pageNumber, CancellationToken token)
    {
        var document = await GetDocumentAsync(readerUri, token).ConfigureAwait(false);
        var image = document.GetElementbyId("img") ?? throw new InvalidDataException("The reader page contains no image.");
        var imageUri = ReadMediaUri(readerUri, image, "src")
            ?? throw new InvalidDataException("The reader page contains no image source.");
        if (imageUri.AbsolutePath.EndsWith("/509.gif", StringComparison.OrdinalIgnoreCase))
            throw new HttpRequestException("The E-Hentai image viewing quota has been exceeded.", null, (HttpStatusCode) 509);

        var (width, height) = ReadImageDimensions(image, image.GetAttributeValue("style", ""));

        var uploadFileName = ReadUploadFileName(document);
        var controls = document.GetElementbyId("i6");
        var reload = ReloadCommand.Match(HtmlEntity.DeEntitize(document.GetElementbyId("loadfail")?.GetAttributeValue("onclick", "") ?? ""));
        return new ReaderPage
        {
            Gid = gid,
            PageIndex = pageNumber - 1,
            Uri = readerUri,
            UploadFileName = uploadFileName,
            ReloadKey = reload.Success ? reload.Groups["key"].Value : null,
            ImageHash = ReadImageHash(controls, readerUri),
            Display = new ReaderImage
            {
                Site = site,
                Uri = imageUri,
                Width = width,
                Height = height,
                FileName = GetImageFileName(Uri.UnescapeDataString(imageUri.Segments[^1]))
            },
            Original = ReadOriginalImage(controls, readerUri, site, uploadFileName)
        };
    }

    private static int ReadPageNumber(Gallery gallery, Uri uri) =>
        TryParsePageUri(uri, out var gid, out _, out var page) && gid == gallery.Gid && page <= gallery.PageCount ? page : 0;

    internal static bool TryParsePageUri(Uri uri, out long gid, out string pageToken, out int pageNumber) =>
        TryParsePageUri(uri, out _, out gid, out pageToken, out pageNumber);

    internal static bool TryParsePageUri(Uri uri, out GallerySite site, out long gid, out string pageToken, out int pageNumber)
    {
        gid = 0;
        pageNumber = 0;
        pageToken = "";
        if (!GallerySites.TryGetSite(uri, out site))
            return false;
        var match = ReaderPath.Match(uri.AbsolutePath);
        if (!match.Success
            || !long.TryParse(match.Groups[2].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out gid)
            || !int.TryParse(match.Groups[3].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out pageNumber))
            return false;
        pageToken = match.Groups[1].Value;
        return gid > 0 && pageNumber > 0;
    }

    private static Uri? ReadMediaUri(Uri readerUri, HtmlNode node, string attribute) =>
        ResolveMediaUri(readerUri, HtmlEntity.DeEntitize(node.GetAttributeValue(attribute, "")));

    private static Uri? ResolveMediaUri(Uri baseUri, string value)
    {
        if (string.IsNullOrWhiteSpace(value) || !Uri.TryCreate(baseUri, value, out var uri)
            || uri.Scheme is not ("http" or "https") || uri.UserInfo.Length is not 0)
            return null;
        if (uri.Scheme is "http" && GalleryId.IsGalleryHost(uri))
        {
            var builder = new UriBuilder(uri)
            {
                Scheme = Uri.UriSchemeHttps,
                Port = -1
            };
            return builder.Uri;
        }
        return uri;
    }

    private static (int Width, int Height) ReadImageDimensions(HtmlNode? image, string style)
    {
        var width = image?.GetAttributeValue("width", -1) ?? -1;
        var height = image?.GetAttributeValue("height", -1) ?? -1;
        foreach (Match dimension in ImageDimensions.Matches(style))
        {
            var value = ParseDimension(dimension.Groups[2].Value);
            if (dimension.Groups[1].Value.Equals("width", StringComparison.OrdinalIgnoreCase))
                width = value;
            else
                height = value;
        }
        return (width, height);
    }

    private static string? ReadImageHash(HtmlNode? controls, Uri readerUri)
    {
        if (controls is null)
            return null;
        foreach (var anchor in controls.Descendants("a"))
        {
            var uri = ReadMediaUri(readerUri, anchor, "href");
            if (uri is not null && GalleryId.IsGalleryHost(uri)
                && HttpUtility.ParseQueryString(uri.Query)["f_shash"] is { Length: > 0 } hash)
                return hash;
        }
        return null;
    }

    private static ReaderImage? ReadOriginalImage(HtmlNode? downloadSection, Uri readerUri, GallerySite site, string? uploadFileName)
    {
        if (downloadSection is null)
            return null;

        foreach (var anchor in downloadSection.Descendants("a"))
        {
            if (ReadMediaUri(readerUri, anchor, "href") is not { } uri || !GalleryId.IsGalleryHost(uri))
                continue;
            if (uri.AbsolutePath is not "/fullimg.php" && uri.Segments is not ["/", "fullimg/", _, ..])
                continue;

            var dimensions = OriginalDimensions.Match(HtmlEntity.DeEntitize(anchor.InnerText));
            return new ReaderImage
            {
                Site = site,
                Uri = new Uri(readerUri, uri.PathAndQuery),
                Width = ParseDimension(dimensions.Groups[1].Value),
                Height = ParseDimension(dimensions.Groups[2].Value),
                FileName = GetImageFileName(HtmlEntity.DeEntitize(anchor.GetAttributeValue("download", ""))) ?? uploadFileName
            };
        }
        return null;
    }

    private static string? ReadUploadFileName(HtmlDocument document)
    {
        // Both copies of the reader caption name the upload, even when the CDN serves a converted WebP.
        if (document.DocumentNode.SelectNodes("//*[@id='i4']/div[1] | //*[@id='i2']/div[last()]") is { } captions)
        {
            foreach (var caption in captions)
            {
                var match = ReaderCaption.Match(HtmlEntity.DeEntitize(caption.InnerText).Trim());
                if (match.Success && GetImageFileName(match.Groups[1].Value) is { } name)
                    return name;
            }
        }
        return null;
    }

    private static string? GetImageFileName(string name)
    {
        if (name.AsSpan().IndexOfAny('/', '\\') >= 0)
            return null;
        return Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".gif" or ".jpg" or ".jpeg" or ".webp" or ".png" or ".apng" => name,
            _ => null
        };
    }

    private static int ParseDimension(string text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var dimension) ? dimension : -1;

    [GeneratedRegex(@"\A/s/([a-fA-F0-9]{10})/([0-9]+)-([0-9]+)\z", RegexOptions.CultureInvariant)]
    private static partial Regex ReaderPath { get; }

    [GeneratedRegex(@"(?:^|;)\s*(width|height)\s*:\s*(\d+)px", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ImageDimensions { get; }

    [GeneratedRegex("""\burl\(\s*(?:"(?<url>[^"]+)"|'(?<url>[^']+)'|(?<url>[^)'"]+))\s*\)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ThumbnailBackground { get; }

    [GeneratedRegex(@"(?:\G\s+|;\s*background-position\s*:\s*)(?:(?<x>-?[0-9]+)px|(?<x>0))\s+(?:(?<y>-?[0-9]+)px|(?<y>0))(?=\s|;|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ThumbnailPosition { get; }

    [GeneratedRegex(@"^Page\s+[0-9]+:\s*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ThumbnailCaption { get; }

    [GeneratedRegex(@"(\d+)\s*[x×]\s*(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex OriginalDimensions { get; }

    [GeneratedRegex(@"\A(.+?)\s+::\s+[0-9]+\s*[x×]\s*[0-9]+\s+::", RegexOptions.CultureInvariant)]
    private static partial Regex ReaderCaption { get; }

    [GeneratedRegex("""^\s*(?:return\s+)?nl\s*\(\s*(?<quote>['"])(?<key>[^'"]+)\k<quote>\s*\)\s*;?\s*$""", RegexOptions.CultureInvariant)]
    private static partial Regex ReloadCommand { get; }
}
