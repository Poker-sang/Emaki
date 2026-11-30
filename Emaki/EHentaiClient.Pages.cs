using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using HtmlAgilityPack;
using Misaki;

namespace Emaki;

public sealed partial class EHentaiClient
{
    // A session's thumbnail layout can vary. Keep its indexes only while the caller retains the gallery.
    private readonly ConditionalWeakTable<Gallery, GalleryIndex> _galleryIndexes = new();
    private readonly ConcurrentDictionary<(Uri Uri, CancellationToken Token), Lazy<Task<ArtworkPage>>> _readerRequests = new();

    private sealed class GalleryIndex
    {
        internal readonly SemaphoreSlim Gate = new(1);
        internal readonly Dictionary<int, Uri[]> Grids = [];
    }

    /// <summary>
    /// Resolves the zero-based page requested by the reader.
    /// </summary>
    public async ValueTask<ArtworkPage> GetPageAsync(Gallery gallery, int pageIndex, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(gallery);
        ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(pageIndex, gallery.PageCount);
        var (start, links) = await GetGridAsync(gallery, pageIndex, token).ConfigureAwait(false);
        return await GetPageAsync(gallery, links[pageIndex - start], token).ConfigureAwait(false);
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
        ArgumentNullException.ThrowIfNull(gallery);
        token.ThrowIfCancellationRequested();
        var pageIndex = 0;
        while (pageIndex < gallery.PageCount)
        {
            var (start, links) = await GetGridAsync(gallery, pageIndex, token).ConfigureAwait(false);
            for (var offset = pageIndex - start; offset < links.Length; ++offset)
            {
                token.ThrowIfCancellationRequested();
                ++pageIndex;
                yield return links[offset];
            }
        }
    }

    private async Task<(int Start, Uri[] Links)> GetGridAsync(Gallery gallery, int pageIndex, CancellationToken token)
    {
        var index = _galleryIndexes.GetValue(gallery, static _ => new GalleryIndex());
        await index.Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!index.Grids.TryGetValue(0, out var first))
            {
                first = await ReadGridAsync(gallery, 0, 0, token).ConfigureAwait(false);
                index.Grids.Add(0, first);
            }
            var grid = pageIndex / first.Length;
            var start = grid * first.Length;
            if (!index.Grids.TryGetValue(grid, out var links))
            {
                links = await ReadGridAsync(gallery, grid, start, token).ConfigureAwait(false);
                if (links.Length != Math.Min(first.Length, gallery.PageCount - start))
                    throw new InvalidDataException("The thumbnail index returned an incomplete range.");
                index.Grids.Add(grid, links);
            }
            return (start, links);
        }
        catch (InvalidDataException)
        {
            // A changed account layout can shift every later index. Measure it again on retry.
            index.Grids.Clear();
            throw;
        }
        finally
        {
            _ = index.Gate.Release();
        }
    }

    private async Task<Uri[]> ReadGridAsync(Gallery gallery, int grid, int start, CancellationToken token)
    {
        var uri = grid is 0 ? gallery.WebsiteUri : new Uri(gallery.WebsiteUri, FormattableString.Invariant($"?p={grid}"));
        var document = await GetDocumentAsync(uri, token).ConfigureAwait(false);
        var thumbnails = document.GetElementbyId("gdt") ?? throw new InvalidDataException("The gallery thumbnail index is missing.");
        var links = new List<Uri>();
        foreach (var anchor in thumbnails.Descendants("a"))
        {
            token.ThrowIfCancellationRequested();
            var href = HtmlEntity.DeEntitize(anchor.GetAttributeValue("href", ""));
            if (!Uri.TryCreate(uri, href, out var link))
                continue;
            var number = ReadPageNumber(gallery, link);
            if (number is 0 || number == start + links.Count && links.Count > 0)
                continue;
            if (number != start + links.Count + 1)
                throw new InvalidDataException($"The thumbnail index is missing gallery page {start + links.Count + 1}.");
            links.Add(new Uri(GalleryBaseUri, link.PathAndQuery));
        }
        if (links.Count is 0)
            throw new InvalidDataException("The gallery thumbnail index contains no reader links.");
        return [.. links];
    }

    /// <summary>
    /// Resolves one reader link to the displayed image and its optional original.
    /// </summary>
    public async Task<ArtworkPage> GetPageAsync(Gallery gallery, Uri pageUri, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(gallery);
        ArgumentNullException.ThrowIfNull(pageUri);
        var link = new Uri(gallery.WebsiteUri, pageUri);
        var number = ReadPageNumber(gallery, link);
        if (number <= 0)
            throw new ArgumentException("The reader link must identify a page of the supplied gallery.", nameof(pageUri));

        var readerUri = new Uri(GalleryBaseUri, link.PathAndQuery);
        token.ThrowIfCancellationRequested();
        // Share simultaneous reads with the same cancellation lifetime. Later reads renew expiring image URLs.
        var key = (readerUri, token);
        var request = _readerRequests.GetOrAdd(key, static (k, client) => new(() => client.ReadImageAsync(k.Uri, k.Token)), this);
        try
        {
            return await request.Value.ConfigureAwait(false);
        }
        finally
        {
            _ = _readerRequests.TryRemove(new KeyValuePair<(Uri, CancellationToken), Lazy<Task<ArtworkPage>>>(key, request));
        }
    }

    private async Task<ArtworkPage> ReadImageAsync(Uri readerUri, CancellationToken token)
    {
        var document = await GetDocumentAsync(readerUri, token).ConfigureAwait(false);
        var image = document.GetElementbyId("img") ?? throw new InvalidDataException("The reader page contains no image.");
        var imageUri = ReadMediaUri(readerUri, image, "src")
            ?? throw new InvalidDataException("The reader page contains no image source.");
        if (imageUri.AbsolutePath.EndsWith("/509.gif", StringComparison.OrdinalIgnoreCase))
            throw new HttpRequestException("The E-Hentai image viewing quota has been exceeded.", null, (HttpStatusCode) 509);

        var width = image.GetAttributeValue("width", -1);
        var height = image.GetAttributeValue("height", -1);
        foreach (Match dimension in ImageDimensions().Matches(image.GetAttributeValue("style", "")))
        {
            var value = ParseDimension(dimension.Groups[2].Value);
            if (dimension.Groups[1].Value.Equals("width", StringComparison.OrdinalIgnoreCase))
                width = value;
            else
                height = value;
        }

        var display = new FileSource(new ImageSize(width, height), imageUri)
        {
            FileName = GetImageFileName(Uri.UnescapeDataString(imageUri.Segments[^1]))
        };
        return new ArtworkPage(display, ReadOriginalImage(document, readerUri));
    }

    private static int ReadPageNumber(Gallery gallery, Uri uri) =>
        TryParsePageUri(uri, out var gid, out _, out var page) && gid == gallery.Gid && page <= gallery.PageCount ? page : 0;

    internal static bool TryParsePageUri(Uri uri, out long gid, out string pageToken, out int pageNumber)
    {
        gid = 0;
        pageNumber = 0;
        pageToken = "";
        if (!GalleryId.IsGalleryHost(uri))
            return false;
        var match = ReaderPath().Match(uri.AbsolutePath);
        if (!match.Success
            || !long.TryParse(match.Groups[2].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out gid)
            || !int.TryParse(match.Groups[3].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out pageNumber))
            return false;
        pageToken = match.Groups[1].Value;
        return gid > 0 && pageNumber > 0;
    }

    private static Uri? ReadMediaUri(Uri readerUri, HtmlNode node, string attribute)
    {
        var value = HtmlEntity.DeEntitize(node.GetAttributeValue(attribute, ""));
        return !string.IsNullOrWhiteSpace(value) && Uri.TryCreate(readerUri, value, out var uri)
            && uri.Scheme is "http" or "https" ? uri : null;
    }

    private static FileSource? ReadOriginalImage(HtmlDocument document, Uri readerUri)
    {
        if (document.GetElementbyId("i6") is not { } downloadSection)
            return null;

        foreach (var anchor in downloadSection.Descendants("a"))
        {
            if (ReadMediaUri(readerUri, anchor, "href") is not { } uri || !GalleryId.IsGalleryHost(uri))
                continue;
            if (uri.AbsolutePath is not "/fullimg.php" && uri.Segments is not ["/", "fullimg/", _, ..])
                continue;

            var dimensions = OriginalDimensions().Match(HtmlEntity.DeEntitize(anchor.InnerText));
            var size = new ImageSize(ParseDimension(dimensions.Groups[1].Value), ParseDimension(dimensions.Groups[2].Value));
            return new FileSource(size, uri)
            {
                FileName = GetImageFileName(HtmlEntity.DeEntitize(anchor.GetAttributeValue("download", ""))) ?? ReadUploadFileName(document)
            };
        }
        return null;
    }

    private static string? ReadUploadFileName(HtmlDocument document)
    {
        // Both copies of the reader caption name the upload, even when the CDN serves a converted WebP.
        var caption = document.DocumentNode.SelectSingleNode("//*[@id='i4']/div[1] | //*[@id='i2']/div[last()]");
        if (caption is null)
            return null;
        var match = ReaderCaption().Match(HtmlEntity.DeEntitize(caption.InnerText).Trim());
        return match.Success ? GetImageFileName(match.Groups[1].Value) : null;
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
    private static partial Regex ReaderPath();

    [GeneratedRegex(@"(?:^|;)\s*(width|height)\s*:\s*(\d+)px", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ImageDimensions();

    [GeneratedRegex(@"(\d+)\s*[x×]\s*(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex OriginalDimensions();

    [GeneratedRegex(@"\A(.+?)\s+::\s+[0-9]+\s+x\s+[0-9]+\s+::", RegexOptions.CultureInvariant)]
    private static partial Regex ReaderCaption();
}
