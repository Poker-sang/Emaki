using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Emaki.Tests;

[TestClass]
public sealed class GallerySearchTests
{
    [TestMethod]
    public async Task LooksUpAKnownImageHashWithoutUploadingAFile()
    {
        const string hash = "0123456789abcdef0123456789abcdef01234567";
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            Assert.AreEqual(HttpMethod.Get, request.Method);
            Assert.AreEqual("/?f_shash=" + hash, request.RequestUri!.PathAndQuery);
            return Task.FromResult(Response("<p>No hits found</p>", "text/html"));
        }));
        using var client = new EHentaiClient(http, http);
        Assert.IsEmpty((await client.LookupImageAsync(hash)).Galleries);
        await Assert.ThrowsAsync<ArgumentException>(() => client.LookupImageAsync("invalid"));
    }

    [TestMethod]
    public async Task FollowsCursorAndYieldsDistinctGalleriesInSiteOrder()
    {
        const string keyword = "artist:a & 画";
        var query = $"?f_search={Uri.EscapeDataString(keyword)}";
        const string firstPage = """
            <a href="/g/99/9999999999/">Outside the result list</a>
            <table class="itg gltc"><tr><td>
              <a href="/g/22/2222222222/">Cover</a>
              <a href="https://e-hentai.org/g/22/2222222222/">Same gallery</a>
              <a href="/tag/other">Tag</a>
            </td></tr></table>
            <a id="unext" href="?f_search=artist%3Aa%20%26%20%E7%94%BB&amp;next=22-3">Next</a>
            """;
        const string secondPage = """
            <div class="gld itg"><div>
              <a href="/g/22/2222222222/">Previous result</a>
              <a href="/g/11/1111111111/">Next result</a>
            </div></div>
            <a id="unext" href="?f_search=artist%3Aa%20%26%20%E7%94%BB&amp;next=22-3">Repeated cursor</a>
            """;
        var requests = 0;
        using var http = new HttpClient(new StubHandler(async (request, token) =>
        {
            requests++;
            if (request.Method == HttpMethod.Get)
            {
                Assert.AreEqual(requests is 1 ? query : query + "&next=22-3", request.RequestUri!.Query);
                return Response(requests is 1 ? firstPage : secondPage, "text/html");
            }

            Assert.AreEqual(HttpMethod.Post, request.Method);
            var gid = requests is 2 ? 22 : 11;
            var galleryToken = requests is 2 ? "2222222222" : "1111111111";
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var list = json.RootElement.GetProperty("gidlist");
            Assert.AreEqual(1, list.GetArrayLength());
            Assert.AreEqual(gid, list[0][0].GetInt32());
            Assert.AreEqual(galleryToken, list[0][1].GetString());
            return Response($$"""
                {"gmetadata":[{"gid":{{gid}},"token":"{{galleryToken}}","title":"Gallery {{gid}}","title_jpn":"",
                "category":"Non-H","thumb":"https://example.org/cover.jpg","uploader":"user","posted":"1700000000",
                "filecount":"1","filesize":123,"expunged":false,"rating":"4.50","tags":[]}]}
                """, "application/json");
        }));
        var client = new EHentaiClient(http, http);
        await using var results = client.SearchAsync(keyword).GetAsyncEnumerator();
        Assert.AreEqual(0, requests);

        Assert.IsTrue(await results.MoveNextAsync());
        Assert.AreEqual("Gallery 22", results.Current.Title);
        Assert.AreEqual(2, requests);
        Assert.IsTrue(await results.MoveNextAsync());
        Assert.AreEqual("Gallery 11", results.Current.Title);
        Assert.IsFalse(await results.MoveNextAsync());
        Assert.AreEqual(4, requests);
    }

    [TestMethod]
    public async Task EmptySearchSkipsMetadataAndUnexpectedHtmlRaisesAnError()
    {
        var pages = new Queue<string>(["<p>No hits found</p>", "<p>Temporarily unavailable</p>"]);
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            Assert.AreEqual(HttpMethod.Get, request.Method);
            return Task.FromResult(Response(pages.Dequeue(), "text/html"));
        }));
        var client = new EHentaiClient(http, http);
        await using var empty = client.SearchAsync("missing").GetAsyncEnumerator();
        Assert.IsFalse(await empty.MoveNextAsync());

        await using var error = client.SearchAsync("unavailable").GetAsyncEnumerator();
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => error.MoveNextAsync().AsTask());
    }

    [TestMethod]
    public async Task CancelledEnumerationSkipsTheFirstRequest()
    {
        using var http = new HttpClient(new StubHandler((_, _) => throw new AssertFailedException("Unexpected request")));
        var client = new EHentaiClient(http, http);
        using var cancellation = new CancellationTokenSource();
        await using var results = client.SearchAsync("art").GetAsyncEnumerator(cancellation.Token);
        await cancellation.CancelAsync();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => results.MoveNextAsync().AsTask());
    }

    private static HttpResponseMessage Response(string body, string mediaType) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, mediaType) };

    [TestMethod]
    public async Task SelectedSiteOwnsSearchResultsAndCursorsWhileRankingsUseTheSharedHost()
    {
        var requests = new List<string>();
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            var uri = request.RequestUri!;
            requests.Add(uri.Host + uri.PathAndQuery);
            return Task.FromResult(uri.AbsolutePath switch
            {
                "/api.php" => Response("""
                    {"gmetadata":[{"gid":42,"token":"0123456789","title":"Gallery","filecount":"1"}]}
                    """, "application/json"),
                "/watched" => Response("""
                    <div class="itg"><a href="/g/42/0123456789/">Gallery</a></div>
                    <a id="uprev" href="https://e-hentai.org/watched?prev=45"></a>
                    <a id="unext" href="?next=40"></a>
                    """, "text/html"),
                _ => Response("<div class='itg'></div>", "text/html")
            });
        }));
        using var client = new EHentaiClient(http, http)
        {
            Configuration = new EmakiConfiguration
            {
                Site = GallerySite.ExHentai
            }
        };
        var page = await client.SearchPageAsync(new GallerySearchOptions { List = GalleryList.Watched });
        var gallery = page.Galleries.Single();
        Assert.AreEqual(GallerySite.ExHentai, gallery.Site);
        Assert.AreEqual("exhentai.org", gallery.WebsiteUri.Host);
        Assert.IsNull(page.PreviousPage);
        Assert.AreEqual("https://exhentai.org/watched?next=40", page.NextPage!.AbsoluteUri);
        _ = await client.LookupImageAsync(new string('a', 40));
        client.Configuration.Site = GallerySite.EHentai;
        _ = await client.SearchPageAsync(new GallerySearchOptions());
        _ = await client.GetRanklistAsync(GalleryRankPeriod.Day);
        CollectionAssert.AreEqual(new[]
        {
            "exhentai.org/watched", "api.e-hentai.org/api.php", $"exhentai.org/?f_shash={new string('a', 40)}",
            "e-hentai.org/", "e-hentai.org/toplist.php?tl=15&p=0"
        }, requests);
    }

    [TestMethod]
    [DataRow("https://exhentai.org/?f_shash=abc", true)]
    [DataRow("https://e-hentai.org/?f_shash=abc", false)]
    [DataRow("https://exhentai.org.example/?f_shash=abc", false)]
    public async Task ExImageLookupSubmitsOnceAndFollowsItsOwnResult(string location, bool accepted)
    {
        var posts = 0;
        var configuration = new EmakiConfiguration { Site = GallerySite.ExHentai };
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            if (request.Method == HttpMethod.Post)
            {
                ++posts;
                configuration.Site = GallerySite.EHentai;
                Assert.AreEqual("https://exhentai.org/upld/image_lookup.php", request.RequestUri!.AbsoluteUri);
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri(location);
                return Task.FromResult(redirect);
            }
            Assert.IsTrue(accepted);
            Assert.AreEqual(location, request.RequestUri!.AbsoluteUri);
            return Task.FromResult(Response("<p>No hits found</p>", "text/html"));
        }));
        using var client = new EHentaiClient(http, http)
        {
            Configuration = configuration
        };
        var result = client.LookupImageAsync(new byte[] { 1 }, "photo.png");
        if (accepted)
            Assert.IsEmpty((await result).Galleries);
        else
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => result);
        Assert.AreEqual(1, posts);
    }

    [TestMethod]
    public async Task MapsStructuredWatchedFiltersAndPreservesBothNavigationLinks()
    {
        var options = new GallerySearchOptions
        {
            List = GalleryList.Watched,
            Keyword = "A&B",
            Tags = [new GallerySearchTag("artist", "two words")],
            Language = "中文",
            IncludedCategories = GalleryCategories.Manga | GalleryCategories.NonH,
            ExpungedOnly = true,
            WithTorrentsOnly = true,
            MinimumPages = 10,
            MaximumPages = 33,
            MinimumRating = 4,
            DisableLanguageFilter = true,
            DisableUploaderFilter = true,
            DisableTagFilter = true,
            PreviousCursor = "42-1",
            SeekDate = new DateOnly(2026, 11, 2)
        };
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            Assert.AreEqual("/watched", request.RequestUri!.AbsolutePath);
            var query = request.RequestUri.Query[1..].Split('&')
                .Select(part => part.Split('=')).ToDictionary(pair => pair[0], pair => Uri.UnescapeDataString(pair[1]));
            Assert.AreEqual("A&B artist:\"two words$\" language:\"中文\"", query["f_search"]);
            Assert.AreEqual("763", query["f_cats"]);
            Assert.AreEqual("10", query["f_spf"]);
            Assert.AreEqual("33", query["f_spt"]);
            Assert.AreEqual("4", query["f_srdd"]);
            Assert.AreEqual("42-1", query["prev"]);
            Assert.AreEqual("2026-11-02", query["seek"]);
            foreach (var key in new[] { "f_sh", "f_sto", "f_sfl", "f_sft", "f_sfu" })
                Assert.AreEqual("on", query[key]);
            return Task.FromResult(Response("""
                <p class="searchtext">Found about 1,000 results.</p><table class="itg"></table>
                <a id="uprev" href="?prev=50-1">previous</a><a id="unext" href="?next=30-1">next</a>
                """, "text/html"));
        }));
        using var client = new EHentaiClient(http, http);
        var result = await client.SearchPageAsync(options);
        Assert.AreEqual("Found about 1,000 results.", result.SearchSummary);
        Assert.AreEqual("/watched?prev=50-1", result.PreviousPage!.PathAndQuery);
        Assert.AreEqual("/watched?next=30-1", result.NextPage!.PathAndQuery);
    }

    [TestMethod]
    public async Task LoadsPopularAndFavoriteListsAndLimitsLinksToTheSameList()
    {
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            Assert.IsTrue(request.RequestUri!.PathAndQuery is "/popular" or "/favorites.php?favcat=7&next=20-3");
            return Task.FromResult(Response("""
                <table class="itg"></table><a id="uprev" href="https://example.org/favorites.php?prev=1"></a>
                <a id="unext" href="/gallerypopups.php?act=other"></a>
                <div class="searchnav"><select><option selected>Favorited Time</option></select></div>
                """, "text/html"));
        }));
        using var client = new EHentaiClient(http, http);
        var popular = await client.SearchPageAsync(new GallerySearchOptions { List = GalleryList.Popular });
        Assert.IsNull(popular.NextPage);
        var favorites = await client.SearchPageAsync(new GallerySearchOptions
        {
            List = GalleryList.Favorites,
            FavoriteFolder = 7,
            NextCursor = "20-3"
        });
        Assert.IsNull(favorites.PreviousPage);
        Assert.AreEqual(FavoriteSortOrder.FavoritedTime, favorites.FavoriteSort);
    }

    [TestMethod]
    [DataRow(GalleryRankPeriod.Day, 15)]
    [DataRow(GalleryRankPeriod.Month, 13)]
    [DataRow(GalleryRankPeriod.Year, 12)]
    [DataRow(GalleryRankPeriod.AllTime, 11)]
    public async Task ReadsNumberedRanklistPages(GalleryRankPeriod period, int list)
    {
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            Assert.AreEqual($"/toplist.php?tl={list}&p=1", request.RequestUri!.PathAndQuery);
            return Task.FromResult(Response($"""
                <table class="itg"></table><table class="ptt"><tr>
                <td><a href="?tl={list}&amp;p=0">&lt;</a></td><td>2</td><td><a href="?tl={list}&amp;p=2">&gt;</a></td>
                </tr></table>
                """, "text/html"));
        }));
        using var client = new EHentaiClient(http, http);
        var result = await client.GetRanklistAsync(period, 1);
        Assert.AreEqual($"?tl={list}&p=0", result.PreviousPage!.Query);
        Assert.AreEqual($"?tl={list}&p=2", result.NextPage!.Query);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task UploadsMultipartImageAndReadsTheRedirectedResults(bool automaticallyFollowed)
    {
        var redirect = new Uri("https://e-hentai.org/?f_shash=abc");
        var bytes = new byte[] { 1, 2, 255 };
        var uploads = 0;
        var reads = 0;
        using var http = new HttpClient(new StubHandler(async (request, token) =>
        {
            if (request.Method == HttpMethod.Post)
            {
                ++uploads;
                Assert.AreEqual("https://upld.e-hentai.org/image_lookup.php", request.RequestUri!.AbsoluteUri);
                var parts = ((MultipartFormDataContent) request.Content!)
                    .ToDictionary(part => part.Headers.ContentDisposition!.Name!.Trim('"'));
                CollectionAssert.AreEquivalent(new[] { "sfile", "f_sfile", "fs_similar" }, parts.Keys.ToArray());
                CollectionAssert.AreEqual(bytes, await parts["sfile"].ReadAsByteArrayAsync(token));
                Assert.AreEqual("image.jpg", parts["sfile"].Headers.ContentDisposition!.FileName!.Trim('"'));
                Assert.AreEqual("File Search", await parts["f_sfile"].ReadAsStringAsync(token));
                if (!automaticallyFollowed)
                {
                    var redirectResponse = new HttpResponseMessage(HttpStatusCode.Found);
                    redirectResponse.Headers.Location = redirect;
                    return redirectResponse;
                }
            }
            else
            {
                ++reads;
                Assert.AreEqual(redirect, request.RequestUri);
            }
            var result = Response("<p>No hits found</p>", "text/html");
            result.RequestMessage = new HttpRequestMessage(HttpMethod.Get, redirect);
            return result;
        }));
        using var client = new EHentaiClient(http, http);
        var page = await client.LookupImageAsync(bytes, "image.jpg", includeExpunged: false);
        Assert.IsEmpty(page.Galleries);
        Assert.AreEqual(1, uploads);
        Assert.AreEqual(automaticallyFollowed ? 0 : 1, reads);
    }

    [TestMethod]
    public async Task RejectsInvalidFiltersAndForeignLookupRedirects()
    {
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            Assert.AreEqual(HttpMethod.Post, request.Method);
            var response = new HttpResponseMessage(HttpStatusCode.Found);
            response.Headers.Location = new Uri("https://example.org/?f_shash=x");
            return Task.FromResult(response);
        }));
        using var client = new EHentaiClient(http, http);
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(
            () => client.SearchPageAsync(new GallerySearchOptions { MinimumPages = 20, MaximumPages = 10 }));
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(
            () => client.SearchPageAsync(new GallerySearchOptions { MinimumRating = 6 }));
        await Assert.ThrowsExactlyAsync<ArgumentException>(
            () => client.SearchPageAsync(new GallerySearchOptions { PreviousCursor = "1", NextCursor = "2" }));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => client.LookupImageAsync(new byte[] { 1 }, "image.jpg"));
    }
}
