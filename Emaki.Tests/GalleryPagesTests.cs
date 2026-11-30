using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Emaki.Tests;

[TestClass]
public sealed class GalleryPagesTests
{
    private static Gallery CreateGallery(int pageCount) => new()
    {
        Gid = 42,
        GalleryToken = "0123456789",
        PageCount = pageCount,
        Title = "Test gallery"
    };

    [TestMethod]
    public async Task ReadsThumbnailIndexesOnDemandAndResolvesOnlyTheRequestedImage()
    {
        var requests = new List<string>();
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            var path = request.RequestUri!.PathAndQuery;
            requests.Add(path);
            var body = path switch
            {
                "/g/42/0123456789/" =>
                    """
                    <div id="gdt" class="gdtc">
                      <a href="/s/aaaaaaaaaa/42-1"><div></div></a>
                      <a href="/s/aaaaaaaaaa/42-1">1</a>
                    </div>
                    """,
                "/g/42/0123456789/?p=1" =>
                    """
                    <div id="gdt"><div class="gdtl">
                      <a href="https://e-hentai.org/s/bbbbbbbbbb/42-2"><img src="thumb.jpg"></a>
                    </div></div>
                    """,
                "/s/bbbbbbbbbb/42-2" =>
                    """
                    <img id="img" src="//cdn.example.org/page.jpg?x=1&amp;y=2" style="height: 900px; width:600px;">
                    <div id="i6"><a href="/fullimg.php?gid=42&amp;page=2">Download original 1200 x 1800 image</a></div>
                    """,
                _ => throw new AssertFailedException($"Unexpected request to {path}.")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }));
        using var client = new EHentaiClient(http, http);
        var gallery = CreateGallery(2);
        await using var links = client.GetPageLinksAsync(gallery).GetAsyncEnumerator();

        Assert.IsTrue(await links.MoveNextAsync());
        Assert.AreEqual("/s/aaaaaaaaaa/42-1", links.Current.AbsolutePath);
        Assert.HasCount(1, requests);
        Assert.IsTrue(await links.MoveNextAsync());
        var page = await client.GetPageAsync(gallery, links.Current);
        Assert.IsFalse(await links.MoveNextAsync());
        Assert.HasCount(3, requests);
        Assert.AreEqual(1, page.SetIndex);
        Assert.AreEqual(new Uri("https://cdn.example.org/page.jpg?x=1&y=2"), page.ImageUri);
        Assert.AreEqual(600, page.Width);
        Assert.AreEqual(900, page.Height);
        Assert.IsNotNull(page.OriginalImage);
        Assert.AreEqual(new Uri("https://e-hentai.org/fullimg.php?gid=42&page=2"), page.OriginalImage.ImageUri);
        Assert.AreEqual(1200, page.OriginalImage.Width);
        Assert.AreEqual(1800, page.OriginalImage.Height);
    }

    [TestMethod]
    public async Task FailingPreloadCanRetryAfterTheQuotaIsRestored()
    {
        var limited = true;
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            var html = request.RequestUri!.AbsolutePath.StartsWith("/g/", StringComparison.Ordinal)
                ? """<div id="gdt"><a href="/s/aaaaaaaaaa/42-1"></a></div>"""
                : limited
                    ? """<img id="img" src="https://ehgt.org/g/509.gif">"""
                    : """<img id="img" src="/page.jpg" width="321" height="456">""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(html) });
        }));
        using var client = new EHentaiClient(http, http);
        var pages = CreateGallery(1).Pages;

        var error = await Assert.ThrowsExactlyAsync<HttpRequestException>(async () => await pages.PreloadListAsync(client));
        Assert.AreEqual((HttpStatusCode) 509, error.StatusCode);
        Assert.IsFalse(pages.IsPreloaded);
        limited = false;
        await pages.PreloadListAsync(client);
        Assert.HasCount(1, pages);
        Assert.AreEqual(new Uri("https://e-hentai.org/page.jpg"), pages[0].ImageUri);
        Assert.AreEqual(321, pages[0].Width);
        Assert.AreEqual(456, pages[0].Height);
    }

    [TestMethod]
    public async Task RejectsMissingPagesAndHonorsCancellationBeforeTheFirstRequest()
    {
        var requests = 0;
        using var http = new HttpClient(new StubHandler((_, _) =>
        {
            ++requests;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""<div id="gdt"><a href="/s/bbbbbbbbbb/42-2"></a></div>""")
            });
        }));
        using var client = new EHentaiClient(http, http);
        var gallery = CreateGallery(2);

        await Assert.ThrowsAsync<OperationCanceledException>(() => client.GetPagesAsync(gallery, new CancellationToken(true)));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.GetPageAsync(gallery, new Uri("https://e-hentai.org/s/aaaaaaaaaa/43-1")));
        Assert.AreEqual(0, requests);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => client.GetPagesAsync(gallery));
        Assert.AreEqual(1, requests);
    }
}
