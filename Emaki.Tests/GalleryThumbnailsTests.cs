using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Emaki.Tests;

[TestClass]
public sealed class GalleryThumbnailsTests
{
    [TestMethod]
    [DataRow("background:url(/sheet.jpg) -100px 0 no-repeat")]
    [DataRow("width:100px;height:120px;background:url(/sheet.jpg) -99999999999px 0 no-repeat")]
    [DataRow("width:100px;height:120px;background:url(/sheet.jpg) -2147483640px 0 no-repeat")]
    [DataRow("width:100px;height:120px;background:url(/sheet.jpg) 20px 0 no-repeat")]
    [DataRow("width:100px;height:120px;background:url(/sheet.jpg) -50% 0 no-repeat")]
    public async Task SpriteWithoutAValidPixelRegionIsOmittedFromPagePreviews(string style)
    {
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            var html = request.RequestUri!.AbsolutePath.StartsWith("/g/", StringComparison.Ordinal)
                ? $"""<div id="gdt"><a href="/s/aaaaaaaaaa/42-1"><div style="{style}"></div></a></div>"""
                : """<img id="img" src="/display.jpg">""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(html)
            });
        }));
        using var client = new EHentaiClient(http, http);
        var gallery = new Gallery
        {
            Gid = 42,
            GalleryToken = "0123456789",
            Title = "Gallery",
            PageCount = 1
        };

        var thumbnail = await client.GetThumbnailAsync(gallery, 0);
        var page = await client.GetPageAsync(gallery, 0);

        Assert.AreEqual(new Uri("https://e-hentai.org/sheet.jpg"), thumbnail.ImageUri);
        Assert.IsNull(thumbnail.Crop);
        Assert.HasCount(1, page.Previews);
        Assert.AreSame(page.Display, page.Previews[0]);
    }

    [TestMethod]
    public async Task LazyPreviewsAndReadersShareIndexesAcrossThumbnailLayouts()
    {
        var requests = new List<string>();
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            var path = request.RequestUri!.PathAndQuery;
            requests.Add(path);
            var html = path switch
            {
                "/g/42/0123456789/" =>
                    """
                    <div id="gdt">
                      <a href="/s/aaaaaaaaaa/42-1">
                        <div title="Page 1: Summer &amp; Winter.jpg" data-orghash="abc123"
                             style="width: 200px; height: 259px; background: transparent url(&quot;/sheet.jpg&quot;) -0px 0 no-repeat"></div>
                      </a>
                      <a href="/s/aaaaaaaaaa/42-2">
                        <div style="width:200px;height:100px;background:url('/sheet.jpg') -200px -10px no-repeat"></div>
                      </a>
                    </div>
                    """,
                "/g/42/0123456789/?p=1" =>
                    """
                    <div id="gdt">
                      <div class="gdtm">
                        <div style="width:100px; height:150px; background:url(//images.example/legacy.jpg) -100px 0 no-repeat">
                          <a href="/s/aaaaaaaaaa/42-3"><img src="/blank.gif" title="Page 3: Three.gif"></a>
                        </div>
                      </div>
                      <div class="gdtl">
                        <a href="/s/aaaaaaaaaa/42-4"><img src="/blank.gif" data-src="/standalone.jpg" width="180" height="200"></a>
                      </div>
                    </div>
                    """,
                "/g/42/0123456789/?p=2" => """<div id="gdt"><a href="/s/aaaaaaaaaa/42-5">5</a></div>""",
                "/s/aaaaaaaaaa/42-3" => """<img id="img" src="/display.gif">""",
                _ => throw new AssertFailedException($"Unexpected request to {path}.")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(html)
            });
        }));
        using var client = new EHentaiClient(http, http);
        var gallery = new Gallery
        {
            Gid = 42,
            GalleryToken = "0123456789",
            Title = "Gallery",
            PageCount = 5
        };
        await using var previews = client.GetThumbnailsAsync(gallery).GetAsyncEnumerator();
        Assert.IsEmpty(requests);
        Assert.IsTrue(await previews.MoveNextAsync());
        var first = previews.Current;
        Assert.AreEqual(0, first.PageIndex);
        Assert.AreEqual(new Rectangle(0, 0, 200, 259), first.Crop);
        Assert.AreEqual("Summer & Winter.jpg", first.UploadFileName);
        Assert.AreEqual("abc123", first.OriginalImageHash);
        Assert.AreEqual(new Uri("https://e-hentai.org/sheet.jpg"), first.ImageUri);
        Assert.IsTrue(await previews.MoveNextAsync());
        Assert.AreEqual(first.ImageUri, previews.Current.ImageUri);
        Assert.AreEqual(new Rectangle(200, 10, 200, 100), previews.Current.Crop);
        Assert.HasCount(1, requests);

        var last = await client.GetThumbnailAsync(gallery, 4);
        Assert.AreEqual(4, last.PageIndex);
        Assert.IsNull(last.ImageUri);
        Assert.IsNull(last.Crop);
        Assert.HasCount(2, requests);

        Assert.IsTrue(await previews.MoveNextAsync());
        var small = previews.Current;
        Assert.AreEqual(new Uri("https://images.example/legacy.jpg"), small.ImageUri);
        Assert.AreEqual(new Rectangle(100, 0, 100, 150), small.Crop);
        Assert.AreEqual("Three.gif", small.UploadFileName);
        Assert.IsTrue(await previews.MoveNextAsync());
        var large = previews.Current;
        Assert.IsNull(large.Crop);
        Assert.AreEqual(180, large.Width);
        Assert.AreEqual(200, large.Height);
        Assert.AreEqual(new Uri("https://e-hentai.org/standalone.jpg"), large.ImageUri);
        Assert.IsTrue(await previews.MoveNextAsync());
        Assert.AreSame(last, previews.Current);
        Assert.IsFalse(await previews.MoveNextAsync());

        var links = await client.GetPageLinksAsync(gallery).ToListAsync();
        var page = await client.GetReaderPageAsync(gallery, 2);
        Assert.AreEqual(small.ReaderUri, links[2]);
        Assert.AreEqual(small.ReaderUri, page.Uri);
        CollectionAssert.AreEqual(new[] { "/g/42/0123456789/", "/g/42/0123456789/?p=2", "/g/42/0123456789/?p=1", "/s/aaaaaaaaaa/42-3" }, requests);
        await Assert.ThrowsAsync<OperationCanceledException>(() => client.GetThumbnailAsync(gallery, 0, new CancellationToken(true)));
    }
}
