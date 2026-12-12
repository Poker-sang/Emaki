using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Emaki.Net;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Misaki;

namespace Emaki.Tests;

[TestClass]
public sealed class ReaderSiteTests
{
    [TestMethod]
    public async Task RawDownloadsUseTheCurrentSiteUnlessTheUrlOrRequestNamesItsOrigin()
    {
        var configuration = new EmakiConfiguration();
        var referrers = new List<string>();
        using var http = new HttpClient(new ImageReferrerHandler(() => configuration.Site, new StubHandler((request, _) =>
        {
            referrers.Add(request.Headers.Referrer!.Host);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        })));
        const string cdn = "https://images.example/file.jpg";
        _ = await http.GetByteArrayAsync(cdn);
        configuration.Site = GallerySite.ExHentai;
        _ = await http.GetByteArrayAsync(cdn);
        _ = await http.GetByteArrayAsync("https://e-hentai.org/fullimg/42/1/file");
        using var request = new HttpRequestMessage(HttpMethod.Get, cdn);
        request.Headers.Referrer = new Uri("https://reader.example/");
        using var response = await http.SendAsync(request);
        CollectionAssert.AreEqual(new[] { "e-hentai.org", "exhentai.org", "e-hentai.org", "reader.example" }, referrers);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MediaUsesReaderOriginUnlessTheCallerSuppliesAReferrer(bool customReferrer)
    {
        var expected = new Uri(customReferrer ? "https://example.org/" : "https://exhentai.org/");
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            Assert.AreEqual(expected, request.Headers.Referrer);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([42])
            });
        }));
        if (customReferrer)
            http.DefaultRequestHeaders.Referrer = expected;
        using var client = new EHentaiClient(http, http);
        var file = new ReaderImage
        {
            Site = GallerySite.ExHentai,
            Uri = new Uri("https://images.example/file.png")
        };
        using var stream = await client.OpenImageAsync(file);
        Assert.AreEqual(42, stream.ReadByte());
    }

    [TestMethod]
    public void AbsoluteGalleryLinksChooseTheirOwnSiteAndCompactIdsUseTheDefault()
    {
        var ex = new GalleryId(42, "abcdef0123", GallerySite.ExHentai);
        var eh = new GalleryId(42, "abcdef0123", GallerySite.EHentai);
        Assert.AreEqual(ex, GalleryId.Parse("http://exhentai.org/g/42/abcdef0123"));
        Assert.AreEqual(ex, GalleryId.Parse("42/ABCDEF0123", GallerySite.ExHentai));
        Assert.AreEqual("42/abcdef0123", ex.ToString());
        Assert.AreEqual(new Uri("https://exhentai.org/g/42/abcdef0123/"), ex.WebsiteUri);
        Assert.AreNotEqual(ex, eh);
        Assert.AreEqual(eh, GalleryId.Parse(ex.ToString()));
        Assert.AreEqual(eh, GalleryId.Parse("https://e-hentai.org/g/42/abcdef0123/?p=1#section", GallerySite.ExHentai));
    }

    [TestMethod]
    [DataRow("42")]
    [DataRow("42/abcdef0123/other")]
    [DataRow("0/abcdef0123")]
    [DataRow("42/bad")]
    [DataRow("https://exhentai.org.example/g/42/abcdef0123/")]
    [DataRow("https://name@e-hentai.org/g/42/abcdef0123/")]
    [DataRow("https://exhentai.org:444/g/42/abcdef0123/")]
    public void MalformedGalleryIdentifiersAreRejected(string value) =>
        Assert.IsFalse(GalleryId.TryParse(value, out _));

    [TestMethod]
    public void GalleryHistoryRestoresTheSiteForVersionsArtistsAndUploaders()
    {
        const string history = """
            {
                "gid":42, "token":"0123456789", "title":"Gallery", "filecount":1, "uploader":"Uploader",
                "tags":["artist:Example"], "parent_gid":7, "parent_key":"0000000007"
            }
            """;
        var gallery = Gallery.Deserialize(history);
        Assert.AreEqual(GallerySite.EHentai, gallery.Site);
        Assert.DoesNotContain("\"site\"", gallery.Serialize());
        gallery.Site = GallerySite.ExHentai;

        var restored = Gallery.Deserialize(gallery.Serialize());

        Assert.AreEqual(GallerySite.ExHentai, restored.Site);
        Assert.AreEqual(GallerySite.ExHentai, restored.Identifier.Site);
        Assert.AreEqual(GallerySite.ExHentai, restored.ParentVersion?.Site);
        Assert.AreEqual(new Uri("https://exhentai.org/g/42/0123456789/"), restored.WebsiteUri);
        Assert.AreEqual("exhentai.org", restored.Authors.Single().WebsiteUri.Host);
        Assert.AreEqual("exhentai.org", restored.Uploaders.Single().WebsiteUri.Host);
    }

    [TestMethod]
    [DataRow(GallerySite.ExHentai, "exhentai.org", "e-hentai.org")]
    [DataRow(GallerySite.EHentai, "e-hentai.org", "exhentai.org")]
    public async Task GalleryReaderAndOriginalStayOnTheOriginWhenTheGridLinksItsMirror(GallerySite site, string host, string mirror)
    {
        var requests = new List<Uri>();
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            var uri = request.RequestUri!;
            requests.Add(uri);
            Assert.AreEqual(host, uri.Host);
            Assert.AreEqual("https", uri.Scheme);
            var body = uri.AbsolutePath switch
            {
                "/g/42/0123456789/" =>
                    $"""
                    <div id="gdt"><a href="http://{mirror}/s/aaaaaaaaaa/42-1">
                        <div style="width: 100px; height: 100px; background: url(/sprite.jpg) -0px 0 no-repeat"></div>
                    </a></div>
                    """,
                "/s/aaaaaaaaaa/42-1" =>
                    $"""
                    <img id="img" src="https://images.example/file.jpg">
                    <div id="i6">
                        <a href="/?f_shash=cafe">Find image</a>
                        <a href="http://{mirror}/fullimg/42/1/example/file">Download original</a>
                        <a id="loadfail" onclick="return nl('alternate');">Reload</a>
                    </div>
                    """,
                _ => throw new AssertFailedException($"Unexpected request to {uri.AbsolutePath}.")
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
                PreferEHentai = false,
                UseOriginalImages = true
            }
        };
        var gallery = new Gallery
        {
            Gid = 42,
            GalleryToken = "0123456789",
            Title = "Gallery",
            PageCount = 1,
            Site = site
        };
        var thumbnail = await client.GetThumbnailAsync(gallery, 0);
        var page = await client.GetReaderPageAsync(gallery, 0);
        var original = Assert.IsInstanceOfType<ReaderImage>(page.Original);
        Assert.AreEqual(new Uri($"https://{host}/s/aaaaaaaaaa/42-1"), page.Uri);
        Assert.AreEqual(page.Uri, thumbnail.ReaderUri);
        Assert.AreEqual(new Uri($"https://{host}/sprite.jpg"), thumbnail.ImageUri);
        Assert.AreEqual(new Uri($"https://{host}/fullimg/42/1/example/file"), original.Uri);
        Assert.AreEqual("images.example", page.Display.Uri.Host);
        Assert.AreEqual(site, page.Display.Site);
        Assert.AreEqual(site, original.Site);
        Assert.AreEqual("cafe", page.ImageHash);

        var refreshed = await client.ReloadReaderPageAsync(page);
        Assert.AreEqual(new Uri($"https://{host}/s/aaaaaaaaaa/42-1?nl=alternate"), refreshed.Uri);
        var misaki = await ((IGetArtworkService) client).GetPageAsync(gallery, 0);
        Assert.AreEqual(original.Uri, Assert.IsInstanceOfType<FileSource>(misaki.Original).Uri);
        var linked = await client.GetPageAsync(gallery, thumbnail.ReaderUri);
        Assert.AreEqual(original.Uri, Assert.IsInstanceOfType<FileSource>(linked.Original).Uri);
        var direct = await client.GetReaderPageAsync(new Uri($"http://{host}/s/aaaaaaaaaa/42-1"));
        Assert.AreEqual(page.Uri, direct.Uri);
        Assert.AreEqual(1, requests.Count(uri => uri.AbsolutePath.StartsWith("/g/", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task ExplicitExHentaiPageAndPreferredEHentaiPageUseTheirOwnThumbnailIndexes()
    {
        var requests = new List<string>();
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            var uri = request.RequestUri!;
            var address = uri.Host + uri.PathAndQuery;
            requests.Add(address);
            var html = address switch
            {
                "exhentai.org/g/42/0123456789/" =>
                    """<div id="gdt"><a href="/s/aaaaaaaaaa/42-1"><img src="/ex-thumb.jpg"></a></div>""",
                "e-hentai.org/g/42/0123456789/" =>
                    """<div id="gdt"><a href="/s/bbbbbbbbbb/42-1"><img src="/eh-thumb.jpg"></a></div>""",
                "exhentai.org/s/aaaaaaaaaa/42-1" or "e-hentai.org/s/bbbbbbbbbb/42-1" =>
                    """<img id="img" src="/display.jpg">""",
                _ => throw new AssertFailedException($"Unexpected request to {address}.")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(html)
            });
        }));
        using var client = new EHentaiClient(http, http)
        {
            Configuration = new EmakiConfiguration
            {
                Site = GallerySite.ExHentai,
                PreferEHentai = true
            }
        };
        var gallery = new Gallery
        {
            Site = GallerySite.ExHentai,
            Gid = 42,
            GalleryToken = "0123456789",
            Title = "Gallery",
            PageCount = 1
        };

        var explicitPage = await client.GetPageAsync(gallery, new Uri("https://exhentai.org/s/aaaaaaaaaa/42-1"));
        var indexedPage = await client.GetPageAsync(gallery, 0);

        client.Configuration.PreferEHentai = false;
        var switched = await client.GetReaderPageAsync(gallery, 0);
        client.Configuration.PreferEHentai = true;
        var restored = await client.GetReaderPageAsync(gallery, 0);
        Assert.AreEqual("exhentai.org", switched.Uri.Host);
        Assert.AreEqual("e-hentai.org", restored.Uri.Host);

        Assert.AreEqual(new Uri("https://exhentai.org/ex-thumb.jpg"), Assert.IsInstanceOfType<FileSource>(explicitPage.Previews[0]).Uri);
        Assert.AreEqual(new Uri("https://e-hentai.org/eh-thumb.jpg"), Assert.IsInstanceOfType<FileSource>(indexedPage.Previews[0]).Uri);
        CollectionAssert.AreEqual(new[]
        {
            "exhentai.org/g/42/0123456789/",
            "exhentai.org/s/aaaaaaaaaa/42-1",
            "e-hentai.org/g/42/0123456789/",
            "e-hentai.org/s/bbbbbbbbbb/42-1",
            "exhentai.org/s/aaaaaaaaaa/42-1",
            "e-hentai.org/s/bbbbbbbbbb/42-1"
        }, requests);
    }

    [TestMethod]
    public async Task CachedExFallbackIsSkippedAfterChangingTheDefaultToPublicWithoutAnExSession()
    {
        var hosts = new List<string>();
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            var host = request.RequestUri!.Host;
            hosts.Add(host);
            return Task.FromResult(host == "e-hentai.org"
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""<div id="gdt"><a href="/s/aaaaaaaaaa/42-1"></a></div>""")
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
        client.Configuration.Site = GallerySite.ExHentai;
        var thumbnail = await client.GetThumbnailAsync(gallery, 0);
        Assert.AreEqual("exhentai.org", thumbnail.ReaderUri.Host);
        client.Configuration.Site = GallerySite.EHentai;
        await Assert.ThrowsExactlyAsync<HttpRequestException>(() => client.GetThumbnailAsync(gallery, 0));
        CollectionAssert.AreEqual(new[] { "e-hentai.org", "exhentai.org", "e-hentai.org" }, hosts);
    }

    [TestMethod]
    [DataRow(true, "e-hentai.org")]
    [DataRow(false, "exhentai.org")]
    public async Task FirstGridSelectsTheSiteForEveryLaterGridAndReader(bool availableOnEH, string host)
    {
        var requests = new List<string>();
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            var uri = request.RequestUri!;
            var address = uri.Host + uri.PathAndQuery;
            requests.Add(address);
            if (!availableOnEH && address is "e-hentai.org/g/42/0123456789/")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            Assert.AreEqual(host, uri.Host);
            var html = uri.PathAndQuery switch
            {
                "/g/42/0123456789/" => """<div id="gdt"><a href="/s/aaaaaaaaaa/42-1"></a></div>""",
                "/g/42/0123456789/?p=2" => """<div id="gdt"><a href="https://e-hentai.org/s/cccccccccc/42-3"></a></div>""",
                "/s/cccccccccc/42-3" => """<img id="img" src="/source.gif">""",
                _ => throw new AssertFailedException($"Unexpected request to {address}.")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(html)
            });
        }));
        using var client = new EHentaiClient(http, http);
        var gallery = new Gallery
        {
            Site = GallerySite.ExHentai,
            Gid = 42,
            GalleryToken = "0123456789",
            Title = "Gallery",
            PageCount = 3
        };

        var page = await client.GetReaderPageAsync(gallery, 2);
        var thumbnail = await client.GetThumbnailAsync(gallery, 2);
        var first = await client.GetThumbnailAsync(gallery, 0);

        Assert.AreEqual(page.Uri, thumbnail.ReaderUri);
        Assert.AreEqual(host, first.ReaderUri.Host);
        Assert.AreEqual(host, page.Uri.Host);
        Assert.AreEqual(host, page.Display.Uri.Host);
        Assert.AreEqual(GallerySite.ExHentai, gallery.Site);
        var expected = new List<string> { "e-hentai.org/g/42/0123456789/" };
        if (!availableOnEH)
            expected.Add("exhentai.org/g/42/0123456789/");
        expected.Add(host + "/g/42/0123456789/?p=2");
        expected.Add(host + "/s/cccccccccc/42-3");
        CollectionAssert.AreEqual(expected, requests);
    }
}
