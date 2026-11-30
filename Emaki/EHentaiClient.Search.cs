using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using HtmlAgilityPack;

namespace Emaki;

public sealed partial class EHentaiClient
{
    /// <summary>
    /// Searches galleries in site order, fetching each result page as it is enumerated.
    /// </summary>
    public async IAsyncEnumerable<Gallery> SearchAsync(string keyword, [EnumeratorCancellation] CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(keyword);
        var pageUri = new Uri(GalleryBaseUri, $"?f_search={Uri.EscapeDataString(keyword)}");
        var visitedPages = new HashSet<Uri>();
        var seenGalleries = new HashSet<GalleryId>();

        while (visitedPages.Add(pageUri))
        {
            token.ThrowIfCancellationRequested();
            var document = await GetDocumentAsync(pageUri, token).ConfigureAwait(false);
            var results = document.DocumentNode.Descendants().FirstOrDefault(node => node.HasClass("itg"));
            if (results is null)
            {
                if (document.DocumentNode.InnerText.Contains("No hits found", StringComparison.OrdinalIgnoreCase))
                    yield break;
                throw new InvalidDataException("E-Hentai did not return a gallery search page.");
            }

            var ids = new List<GalleryId>();
            foreach (var link in results.Descendants("a"))
            {
                var href = HtmlEntity.DeEntitize(link.GetAttributeValue("href", ""));
                if (Uri.TryCreate(pageUri, href, out var galleryUri)
                    && GalleryId.TryParse(galleryUri.AbsoluteUri, out var id)
                    && seenGalleries.Add(id))
                    ids.Add(id);
            }

            if (ids.Count > 0)
            {
                var galleries = await GetGalleriesAsync(ids, token).ConfigureAwait(false);
                foreach (var gallery in galleries)
                {
                    token.ThrowIfCancellationRequested();
                    yield return gallery;
                }
            }

            var next = document.GetElementbyId("unext")?.GetAttributeValue("href", "");
            if (string.IsNullOrWhiteSpace(next)
                || !Uri.TryCreate(pageUri, HtmlEntity.DeEntitize(next), out var nextUri)
                || !GalleryBaseUri.IsBaseOf(nextUri)
                || nextUri.AbsolutePath != GalleryBaseUri.AbsolutePath)
                yield break;
            pageUri = nextUri;
        }
    }
}
