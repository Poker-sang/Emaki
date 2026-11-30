using System;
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
    /// <summary>Enumerates reader links in gallery order, fetching each thumbnail index as needed.</summary>
    public async IAsyncEnumerable<Uri> GetPageLinksAsync(Gallery gallery, [EnumeratorCancellation] CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(gallery);
        token.ThrowIfCancellationRequested();
        var pagesRead = 0;
        for (var index = 0; pagesRead < gallery.PageCount; ++index)
        {
            var indexUri = index is 0 ? gallery.WebsiteUri : new Uri(gallery.WebsiteUri, $"?p={index}");
            var document = await GetDocumentAsync(indexUri, token).ConfigureAwait(false);
            var thumbnails = document.GetElementbyId("gdt")
                ?? throw new InvalidDataException("The gallery thumbnail index is missing.");
            var previousCount = pagesRead;
            foreach (var anchor in thumbnails.Descendants("a"))
            {
                token.ThrowIfCancellationRequested();
                var href = HtmlEntity.DeEntitize(anchor.GetAttributeValue("href", ""));
                if (!Uri.TryCreate(indexUri, href, out var pageUri))
                    continue;
                var number = ReadPageNumber(gallery, pageUri);
                if (number <= pagesRead)
                    continue;
                if (number != pagesRead + 1)
                    throw new InvalidDataException($"The thumbnail index is missing gallery page {pagesRead + 1}.");
                ++pagesRead;
                yield return new Uri(GalleryBaseUri, pageUri.PathAndQuery);
            }

            if (pagesRead == previousCount)
                throw new InvalidDataException($"The thumbnail index ended before gallery page {pagesRead + 1}.");
        }
    }

    /// <summary>Resolves one reader link to the displayed image and its optional original.</summary>
    public async Task<GalleryPage> GetPageAsync(Gallery gallery, Uri pageUri, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(gallery);
        ArgumentNullException.ThrowIfNull(pageUri);
        var link = new Uri(gallery.WebsiteUri, pageUri);
        var number = ReadPageNumber(gallery, link);
        if (number <= 0)
            throw new ArgumentException("The reader link must identify a page of the supplied gallery.", nameof(pageUri));

        var readerUri = new Uri(GalleryBaseUri, link.PathAndQuery);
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

        return new GalleryPage(gallery, number - 1, readerUri, imageUri, width, height)
        {
            OriginalImage = ReadOriginalImage(document, readerUri)
        };
    }

    /// <summary>Resolves all gallery pages for the Misaki image set.</summary>
    public async Task<IReadOnlyList<ISingleImage>> GetPagesAsync(Gallery gallery, CancellationToken token = default)
    {
        var pages = new List<ISingleImage>();
        await foreach (var link in GetPageLinksAsync(gallery, token).ConfigureAwait(false))
            pages.Add(await GetPageAsync(gallery, link, token).ConfigureAwait(false));
        return pages;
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

    private static ImageFrame? ReadOriginalImage(HtmlDocument document, Uri readerUri)
    {
        var anchor = document.GetElementbyId("i6")?.SelectSingleNode(".//a[contains(@href,'fullimg.php')]");
        if (anchor is null || ReadMediaUri(readerUri, anchor, "href") is not { } uri)
            return null;
        var dimensions = OriginalDimensions().Match(HtmlEntity.DeEntitize(anchor.InnerText));
        return new ImageFrame
        {
            ImageUri = uri,
            Width = ParseDimension(dimensions.Groups[1].Value),
            Height = ParseDimension(dimensions.Groups[2].Value)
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
}
