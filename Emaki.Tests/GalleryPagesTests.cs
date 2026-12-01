using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Misaki;

namespace Emaki.Tests;

[TestClass]
public sealed class GalleryPagesTests
{
    [TestMethod]
    public async Task NativeReaderRetainsMetadataAndUsesTheCurrentReloadKey()
    {
        var requests = 0;
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            var uri = request.RequestUri!;
            var query = HttpUtility.ParseQueryString(uri.Query);
            Assert.AreEqual("e-hentai.org", uri.Host);
            Assert.AreEqual("/s/aaaaaaaaaa/42-1", uri.AbsolutePath);
            Assert.AreEqual("on", query["view"]);
            StringAssert.Contains(uri.Query, "opaque=a%20b%2Bc&repeat=1&repeat=2");
            Assert.AreEqual(requests++ is 0 ? "previous" : "alternate+A&B", query["nl"]);
            Assert.HasCount(1, query.GetValues("nl")!);
            var html = $"""
                <img id="img" src="https://images.example/file-{requests}.webp" width="100" height="120">
                <div id="i2"><div>Navigation only</div></div>
                <div id="i4"><div>Sample.gif :: 200 x 240 :: 300 KiB</div></div>
                <div id="i6">
                    <a href="/?f_shash=0123456789abcdef">Find similar</a>
                    <a href="/fullimg/42/1/example/sample">Download original 200 x 240 image</a>
                    <a id="loadfail" onclick="return nl('alternate+A&amp;B');">Reload</a>
                </div>
                """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(html)
            });
        }));
        using var client = new EHentaiClient(http, http);
        var uri = new Uri("https://e-hentai.org/s/aaaaaaaaaa/42-1?view=on&opaque=a%20b%2Bc&repeat=1&repeat=2&nl=previous");

        var first = await client.GetReaderPageAsync(uri);
        Assert.AreEqual(uri, first.Uri);
        Assert.AreEqual(42L, first.Gid);
        Assert.AreEqual(0, first.PageIndex);
        Assert.AreEqual("Sample.gif", first.UploadFileName);
        Assert.AreEqual("0123456789abcdef", first.ImageHash);
        Assert.AreEqual("alternate+A&B", first.ReloadKey);
        Assert.AreEqual("file-1.webp", first.Display.FileName);
        Assert.AreEqual(100, first.Display.Width);
        Assert.AreEqual("Sample.gif", first.Original!.FileName);
        Assert.AreEqual(240, first.Original.Height);

        var fresh = await client.ReloadReaderPageAsync(first);
        Assert.AreEqual("file-2.webp", fresh.Display.FileName);
        Assert.AreEqual(2, requests);
    }

    [TestMethod]
    public async Task NativeReaderRejectsForeignLinksAndMissingReloadKeys()
    {
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            var body = request.RequestUri!.AbsolutePath.StartsWith("/g/", StringComparison.Ordinal)
                ? """<div id="gdt"><a href="/s/aaaaaaaaaa/42-1"></a></div>"""
                : """<img id="img" src="/image.gif"><a id="loadfail" onclick="other('value')">Reload</a>""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body)
            });
        }));
        using var client = new EHentaiClient(http, http);

        var page = await client.GetReaderPageAsync(CreateGallery(1), 0);
        Assert.AreEqual(new Uri("https://e-hentai.org/s/aaaaaaaaaa/42-1"), page.Uri);
        Assert.IsNull(page.ReloadKey);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => client.ReloadReaderPageAsync(page));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.GetReaderPageAsync(new Uri("https://example.org/s/aaaaaaaaaa/42-1")));
    }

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
                      <a href="https://e-hentai.org/s/bbbbbbbbbb/42-2"><img src="/thumb.jpg" width="180" height="270"></a>
                    </div></div>
                    """,
                "/s/bbbbbbbbbb/42-2" =>
                    """
                    <img id="img" src="//cdn.example.org/page.jpg?x=1&amp;y=2" style="height: 900px; width:600px;">
                    <div id="i4"><div>Summer &amp; Winter.png :: 600 x 900 :: 79.41 KiB</div></div>
                    <div id="i6"><a href="/fullimg.php?gid=42&amp;page=2">Download original 1200 x 1800 image</a></div>
                    """,
                _ => throw new AssertFailedException($"Unexpected request to {path}.")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body)
            });
        }));
        using var client = new EHentaiClient(http, http)
        {
            Configuration = new EmakiConfiguration
            {
                UseOriginalImages = true
            }
        };
        var gallery = CreateGallery(2);
        await using var links = client.GetPageLinksAsync(gallery).GetAsyncEnumerator();

        Assert.IsTrue(await links.MoveNextAsync());
        Assert.AreEqual("/s/aaaaaaaaaa/42-1", links.Current.AbsolutePath);
        Assert.HasCount(1, requests);
        Assert.IsTrue(await links.MoveNextAsync());
        var page = await client.GetPageAsync(gallery, links.Current);
        Assert.IsFalse(await links.MoveNextAsync());
        Assert.HasCount(3, requests);
        var display = Assert.IsInstanceOfType<FileSource>(page.Display);
        Assert.AreEqual(new Uri("https://cdn.example.org/page.jpg?x=1&y=2"), display.Uri);
        Assert.AreEqual("page.jpg", display.FileName);
        Assert.AreEqual(600, display.Width);
        Assert.AreEqual(900, display.Height);
        var original = Assert.IsInstanceOfType<FileSource>(page.Original);
        Assert.AreEqual(new Uri("https://e-hentai.org/fullimg.php?gid=42&page=2"), original.Uri);
        Assert.AreEqual("Summer & Winter.png", original.FileName);
        Assert.AreEqual(1200, original.Width);
        Assert.AreEqual(1800, original.Height);
        Assert.HasCount(2, page.Previews);
        var thumbnail = Assert.IsInstanceOfType<FileSource>(page.Previews[0]);
        Assert.AreEqual(new Uri("https://e-hentai.org/thumb.jpg"), thumbnail.Uri);
        Assert.AreEqual(180, thumbnail.Width);
        Assert.AreEqual(270, thumbnail.Height);
        Assert.AreSame(display, page.Previews[1]);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MapsTheRequestedSpriteTileAndAppliesTheCurrentOriginalPreference(bool useReaderUri)
    {
        const string gridPath = "/g/42/0123456789/";
        var readerPath = useReaderUri ? "/s/bbbbbbbbbb/42-2?nl=reload" : "/s/bbbbbbbbbb/42-2";
        var requests = new List<string>();
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            var path = request.RequestUri!.PathAndQuery;
            requests.Add(path);
            var html = path switch
            {
                gridPath =>
                    """
                    <div id="gdt">
                        <a href="/s/aaaaaaaaaa/42-1"><div style="width:100px;height:120px;background:url(/sheet.jpg) 0 0"></div></a>
                        <a href="/s/bbbbbbbbbb/42-2"><div style="width:90px;height:130px;background:url(/sheet.jpg) -100px -10px"></div></a>
                    </div>
                    """,
                _ when path == readerPath =>
                    """
                    <img id="img" src="/display.webp">
                    <div id="i6"><a href="/fullimg.php?gid=42&amp;page=2">Download original</a></div>
                    """,
                _ => throw new AssertFailedException($"Unexpected request to {path}.")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(html) });
        }));
        using var client = new EHentaiClient(http, http);
        var gallery = CreateGallery(2);
        Task<ArtworkPage> GetPageAsync() => useReaderUri
            ? client.GetPageAsync(gallery, new Uri(gallery.WebsiteUri, readerPath))
            : ((IGetArtworkService) client).GetPageAsync(gallery, 1).AsTask();

        var page = await GetPageAsync();
        Assert.HasCount(2, page.Previews);
        var tile = Assert.IsInstanceOfType<SpriteRegionSource>(page.Previews[0]);
        Assert.AreEqual(new Uri("https://e-hentai.org/sheet.jpg"), tile.Uri);
        Assert.AreEqual(new Rectangle(100, 10, 90, 130), tile.Region);
        Assert.AreEqual(90, tile.Width);
        Assert.AreEqual(130, tile.Height);
        var display = Assert.IsInstanceOfType<FileSource>(page.Display);
        Assert.AreEqual(new Uri("https://e-hentai.org/display.webp"), display.Uri);
        Assert.AreSame(display, page.Previews[1]);
        Assert.AreSame(display, page.Original);
        CollectionAssert.AreEquivalent(new[] { gridPath, readerPath }, requests);

        client.Configuration.UseOriginalImages = true;
        var originalEnabled = await GetPageAsync();
        var original = Assert.IsInstanceOfType<FileSource>(originalEnabled.Original);
        Assert.AreEqual(new Uri("https://e-hentai.org/fullimg.php?gid=42&page=2"), original.Uri);
        Assert.AreSame(originalEnabled.Display, originalEnabled.Previews[1]);
        CollectionAssert.AreEquivalent(new[] { gridPath, readerPath, readerPath }, requests);
    }

    [TestMethod]
    public async Task FailingReaderRequestCanRetryAfterTheQuotaIsRestored()
    {
        var limited = true;
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            var html = request.RequestUri!.AbsolutePath.StartsWith("/g/", StringComparison.Ordinal)
                ? """<div id="gdt"><a href="/s/aaaaaaaaaa/42-1"></a></div>"""
                : limited
                    ? """<img id="img" src="https://ehgt.org/g/509.gif">"""
                    : """<img id="img" src="/animation.gif" width="321" height="456">""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(html)
            });
        }));
        using var client = new EHentaiClient(http, http);
        var gallery = CreateGallery(1);

        var error = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => client.GetPageAsync(gallery, 0).AsTask());
        Assert.AreEqual((HttpStatusCode) 509, error.StatusCode);
        limited = false;
        var page = await client.GetPageAsync(gallery, 0);
        var display = Assert.IsInstanceOfType<FileSource>(page.Display);
        Assert.AreEqual(new Uri("https://e-hentai.org/animation.gif"), display.Uri);
        Assert.AreEqual(321, display.Width);
        Assert.AreEqual(456, display.Height);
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

        await Assert.ThrowsAsync<OperationCanceledException>(() => client.GetPageAsync(gallery, 0, new CancellationToken(true)).AsTask());
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.GetPageAsync(gallery, new Uri("https://e-hentai.org/s/aaaaaaaaaa/43-1")));
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => client.GetPageAsync(gallery, 2).AsTask());
        Assert.AreEqual(0, requests);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => client.GetPageAsync(gallery, 0).AsTask());
        Assert.AreEqual(1, requests);
    }

    [TestMethod]
    public async Task SeekingToTheLastGridSkipsIntermediateGridsAndSharesLinksBetweenReaders()
    {
        var requests = new List<string>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new HttpClient(new StubHandler(async (request, token) =>
        {
            var path = request.RequestUri!.PathAndQuery;
            lock (requests)
                requests.Add(path);
            var body = path switch
            {
                "/g/42/0123456789/" => Grid(1, 2),
                "/g/42/0123456789/?p=4" => Grid(9, 2),
                "/s/aaaaaaaaaa/42-9" or "/s/aaaaaaaaaa/42-10" => """<img id="img" src="/display.jpg">""",
                _ => throw new AssertFailedException($"Unexpected request to {path}.")
            };
            if (path.Contains("?p=4", StringComparison.Ordinal))
            {
                started.TrySetResult();
                await resume.Task.WaitAsync(token);
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body)
            };
        }));
        using var client = new EHentaiClient(http, http);
        IGetArtworkService service = client;
        var gallery = CreateGallery(10);
        var ninth = service.GetPageAsync(gallery, 8).AsTask();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var tenth = service.GetPageAsync(gallery, 9).AsTask();
        resume.SetResult();
        var pages = await Task.WhenAll(ninth, tenth);
        Assert.IsTrue(pages.All(page => page.Display is FileSource));
        CollectionAssert.AreEquivalent(new[] { "/g/42/0123456789/", "/g/42/0123456789/?p=4", "/s/aaaaaaaaaa/42-9", "/s/aaaaaaaaaa/42-10" }, requests);

        static string Grid(int start, int count) =>
            "<div id='gdt'>" + string.Concat(Enumerable.Range(start, count).Select(i => $"<a href='/s/aaaaaaaaaa/42-{i}'></a>")) + "</div>";
    }

    [TestMethod]
    [DataRow("", "", null)]
    [DataRow("<div id='i2'><div>../upload.png :: 600 x 900 :: 2 KiB</div></div>", "", null)]
    [DataRow("<div id='i2'><div>upload.gif :: 600 x 900 :: 2 KiB</div></div>", "", "upload.gif")]
    [DataRow("", "download='named-original.png'", "named-original.png")]
    public async Task OriginalFileNameComesFromUploadMetadata(string caption, string attributes, string? expected)
    {
        var html = $"""
            <img id="img" src="/resized.webp">
            {caption}
            <div id="i6">
                <a href="/?from=fullimg.php">Gallery</a>
                <a href="https://e-hentai.org/fullimg/42/1/example/sample" {attributes}>Download original</a>
            </div>
            """;
        using var http = new HttpClient(new StubHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(html)
            })));
        using var client = new EHentaiClient(http, http);
        var uri = new Uri("https://e-hentai.org/s/aaaaaaaaaa/42-1");

        var page = await client.GetReaderPageAsync(uri);

        Assert.AreEqual("resized.webp", page.Display.FileName);
        var original = Assert.IsInstanceOfType<ReaderImage>(page.Original);
        Assert.AreEqual(new Uri("https://e-hentai.org/fullimg/42/1/example/sample"), original.Uri);
        Assert.AreEqual(expected, original.FileName);
    }

    [TestMethod]
    public async Task WithoutAValidOriginalLinkOrThumbnailMisakiReusesTheReaderDisplay()
    {
        const string html = """
            <img id="img" src="/resized.webp">
            <a href="/fullimg/42/1/example/sample">Outside the download section</a>
            <div id="i6">
                <a href="/?from=fullimg.php">Gallery</a>
                <a href="https://other.example/fullimg/42/1/example/sample">External link</a>
                <a href="/fullimg-preview/42/1">Preview</a>
            </div>
            """;
        var uri = new Uri("https://e-hentai.org/s/aaaaaaaaaa/42-1");
        var gallery = CreateGallery(1);
        var requests = new List<Uri>();
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            var address = request.RequestUri!;
            requests.Add(address);
            var body = address == uri ? html
                : address == gallery.WebsiteUri ? """<div id="gdt"><a href="/s/aaaaaaaaaa/42-1"></a></div>"""
                : throw new AssertFailedException($"Unexpected request to {address}.");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body)
            });
        }));
        using var client = new EHentaiClient(http, http)
        {
            Configuration = new EmakiConfiguration
            {
                UseOriginalImages = true
            }
        };

        var page = await client.GetReaderPageAsync(uri);

        Assert.IsNull(page.Original);
        Assert.AreEqual(new Uri("https://e-hentai.org/resized.webp"), page.Display.Uri);
        var mapped = await client.GetPageAsync(gallery, uri);
        Assert.AreEqual(page.Display.Uri, Assert.IsInstanceOfType<FileSource>(mapped.Display).Uri);
        Assert.AreSame(mapped.Display, mapped.Previews.Single());
        Assert.AreSame(mapped.Display, mapped.Original);
        CollectionAssert.AreEquivalent(new[] { uri, gallery.WebsiteUri, uri }, requests);
    }

    [TestMethod]
    public async Task OverlappingRequestsForTheSamePageShareTheReaderRequest()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = 0;
        using var http = new HttpClient(new StubHandler(async (request, token) =>
        {
            Interlocked.Increment(ref requests);
            _ = started.TrySetResult();
            await resume.Task.WaitAsync(token);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""<img id="img" src="/page.jpg">""")
            };
        }));
        using var client = new EHentaiClient(http, http);
        var uri = new Uri("https://e-hentai.org/s/aaaaaaaaaa/42-1");
        var first = client.GetReaderPageAsync(uri);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = client.GetReaderPageAsync(uri);
        resume.SetResult();
        await Task.WhenAll(first, second);
        Assert.AreEqual(1, requests);
        _ = await client.GetReaderPageAsync(uri);
        Assert.AreEqual(2, requests);
    }
}
