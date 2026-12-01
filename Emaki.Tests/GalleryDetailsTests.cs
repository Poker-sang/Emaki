using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Emaki.Tests;

[TestClass]
public sealed class GalleryDetailsTests
{
    private static readonly GalleryId _gallery = new(42, "0123456789");
    private const string DetailPage = """
        <script>var apiuid = 123; var apikey = "testKey";</script><h1 id="gn">Gallery &amp; more</h1>
        <div id="gdd"><table><tr><td>Length:</td><td>7 pages</td></tr><tr><td>Parent:</td><td><a href="/g/39/abcdef0123/">Earlier</a></td></tr></table></div>
        <div id="gnd"><a href="/g/45/abcdef0123/">New version</a>, added 2026-10-25 01:05</div>
        <div id="favcount">Once</div><div id="gdc">Non-H</div>
        <div id="taglist"><div id="td_artist:test_name" class="gtl"><a class="tdn">test name</a></div></div>
        <div id="gd5"><a onclick="return pop('/archiver.php?gid=42&amp;token=0123456789&amp;or=1')" href="#">Archive</a>
        <a href="https://e-hentai.org.example/gallerytorrents.php">Other</a></div>
        <div id="cdiv"><div class="c1"><div class="c2"><div class="c3">Posted on 10 March 2022, 03:49 by: <a href="/uploader/User">User</a>
        <a href="https://forums.e-hentai.org/index.php?showuser=456">Profile</a></div>
        <div class="c4"><a>Edit</a></div><div class="c5 nosel">Score <span>+2</span></div></div>
        <div class="c6" id="comment_12">A &amp; B <b>test</b></div></div></div>
        """;

    [TestMethod]
    [DataRow(GallerySite.ExHentai, GallerySite.EHentai, true, true, "e-hentai.org", GallerySite.EHentai)]
    [DataRow(GallerySite.ExHentai, GallerySite.EHentai, true, false, "e-hentai.org,exhentai.org", GallerySite.ExHentai)]
    [DataRow(GallerySite.ExHentai, GallerySite.EHentai, false, true, "exhentai.org", GallerySite.ExHentai)]
    [DataRow(GallerySite.EHentai, GallerySite.ExHentai, false, false, "e-hentai.org,exhentai.org", GallerySite.ExHentai)]
    public async Task DetailRoutesReportTheSiteThatAnswered(
        GallerySite input,
        GallerySite configured,
        bool preferEH,
        bool availableOnEH,
        string expectedHosts,
        GallerySite expectedSite)
    {
        var hosts = new List<string>();
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            hosts.Add(request.RequestUri!.Host);
            Assert.AreEqual("?hc=1", request.RequestUri.Query);
            return Task.FromResult(request.RequestUri.Host == "e-hentai.org" && !availableOnEH
                ? new HttpResponseMessage(HttpStatusCode.Gone)
                : Reply(DetailPage));
        }));
        using var client = new EHentaiClient(http, http)
        {
            Configuration = new EmakiConfiguration
            {
                Site = configured,
                PreferEHentai = preferEH
            }
        };
        var gallery = new Gallery
        {
            Site = input,
            Gid = _gallery.Gid,
            GalleryToken = _gallery.Token,
            Title = "Test",
            PageCount = 1
        };
        var details = await client.GetGalleryDetailsAsync(gallery, true);
        Assert.AreEqual(expectedHosts, string.Join(',', hosts));
        Assert.AreEqual(expectedSite, details.Id.Site);
        Assert.AreEqual(expectedSite, details.ApiSession!.Site);
        Assert.AreEqual(expectedSite, details.Parent?.Site);
        Assert.AreEqual(expectedSite, details.NewerVersions.Single().Id.Site);
        Assert.AreEqual(hosts[^1], details.ArchiveUri!.Host);
    }

    [TestMethod]
    [DataRow(403, "")]
    [DataRow(429, "")]
    [DataRow(509, "")]
    [DataRow(500, "")]
    [DataRow(200, "<div>Your IP address is temporarily banned</div>")]
    [DataRow(200, "<input type='password'>")]
    [DataRow(200, "<div id='gn'> </div>")]
    public async Task AccessErrorsAndMalformedDetailsStayOnTheFirstSite(int code, string content)
    {
        var hosts = new List<string>();
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            hosts.Add(request.RequestUri!.Host);
            var response = Reply(content);
            response.StatusCode = (HttpStatusCode) code;
            return Task.FromResult(response);
        }));
        using var client = new EHentaiClient(http, http)
        {
            Configuration = new EmakiConfiguration
            {
                Site = GallerySite.ExHentai
            }
        };
        if (code != 200)
            await Assert.ThrowsExactlyAsync<HttpRequestException>(() => client.GetGalleryDetailsAsync(_gallery));
        else if (content.Contains("password", StringComparison.Ordinal))
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => client.GetGalleryDetailsAsync(_gallery));
        else
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => client.GetGalleryDetailsAsync(_gallery));
        Assert.AreEqual("e-hentai.org", string.Join(',', hosts));
    }

    [TestMethod]
    public async Task MissingGalleryHtmlFallsBackOnlyWithAnExSession()
    {
        var hosts = new List<string>();
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            hosts.Add(request.RequestUri!.Host);
            return Task.FromResult(Reply(request.RequestUri.Host == "exhentai.org"
                ? DetailPage
                : "<div class='d'><p>This gallery is unavailable.</p></div>"));
        }));
        using var publicClient = new EHentaiClient(http, http);
        var error = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => publicClient.GetGalleryDetailsAsync(_gallery));
        Assert.AreEqual(HttpStatusCode.NotFound, error.StatusCode);
        using var memberClient = new EHentaiClient(http, http)
        {
            Configuration = new EmakiConfiguration
            {
                Site = GallerySite.ExHentai
            }
        };
        Assert.AreEqual(GallerySite.ExHentai, (await memberClient.GetGalleryDetailsAsync(_gallery)).Id.Site);
        Assert.AreEqual("e-hentai.org,e-hentai.org,exhentai.org", string.Join(',', hosts));
    }

    [TestMethod]
    public async Task CancellationPreventsFallbackAfterAFirstSiteMiss()
    {
        using var cancellation = new CancellationTokenSource();
        var hosts = new List<string>();
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            hosts.Add(request.RequestUri!.Host);
            cancellation.Cancel();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }));
        using var client = new EHentaiClient(http, http)
        {
            Configuration = new EmakiConfiguration
            {
                Site = GallerySite.ExHentai
            }
        };
        await Assert.ThrowsAsync<OperationCanceledException>(() => client.GetGalleryDetailsAsync(_gallery, token: cancellation.Token));
        Assert.AreEqual("e-hentai.org", string.Join(',', hosts));
    }

    [TestMethod]
    public async Task BothMissingSitesPreserveTheFirstError()
    {
        var hosts = new List<string>();
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            hosts.Add(request.RequestUri!.Host);
            return Task.FromResult(new HttpResponseMessage(
                request.RequestUri.Host == "e-hentai.org" ? HttpStatusCode.Gone : HttpStatusCode.NotFound));
        }));
        using var client = new EHentaiClient(http, http)
        {
            Configuration = new EmakiConfiguration
            {
                Site = GallerySite.ExHentai
            }
        };
        var error = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => client.GetGalleryDetailsAsync(_gallery));
        Assert.AreEqual(HttpStatusCode.Gone, error.StatusCode);
        Assert.AreEqual("e-hentai.org,exhentai.org", string.Join(',', hosts));
    }

    [TestMethod]
    public async Task TransportFailureAndMissingWriteAreNotRetried()
    {
        var requests = new List<string>();
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            requests.Add($"{request.Method} {request.RequestUri!.Host}");
            if (request.Method == HttpMethod.Get)
                throw new HttpRequestException("Connection reset.");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }));
        using var client = new EHentaiClient(http, http)
        {
            Configuration = new EmakiConfiguration
            {
                Site = GallerySite.ExHentai
            }
        };
        await Assert.ThrowsExactlyAsync<HttpRequestException>(() => client.GetGalleryDetailsAsync(_gallery));
        await Assert.ThrowsExactlyAsync<HttpRequestException>(() => client.PostCommentAsync(_gallery, "test"));
        Assert.AreEqual("GET e-hentai.org,POST e-hentai.org", string.Join(',', requests));
    }

    [TestMethod]
    public async Task WritesStayOnTheChosenSiteAndKeysStayWithTheirIssuer()
    {
        var writes = new List<string>();
        var reads = new List<string>();
        using var http = new HttpClient(new StubHandler(async (request, token) =>
        {
            if (request.Method == HttpMethod.Get)
            {
                reads.Add(request.RequestUri!.Host);
                return Reply(DetailPage);
            }
            writes.Add(request.RequestUri!.AbsoluteUri);
            if (request.RequestUri.Host == "api.e-hentai.org")
                return Reply("""{"comment_score":5}""");
            if (request.RequestUri.AbsolutePath == "/api.php")
            {
                using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                return Reply(json.RootElement.GetProperty("method").GetString() == "tagsuggest" ? """{"tags":[]}""" : "{}");
            }
            return Reply("");
        }));
        using var client = new EHentaiClient(http, http)
        {
            Configuration = new EmakiConfiguration
            {
                Site = GallerySite.ExHentai
            }
        };
        var ex = new GalleryId(_gallery.Gid, _gallery.Token, GallerySite.ExHentai);
        var ehDetails = await client.GetGalleryDetailsAsync(ex);
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.VoteTagAsync(ex, ehDetails.ApiSession!, "test", true));
        Assert.AreEqual(5, await client.VoteCommentAsync(ehDetails.Id, ehDetails.ApiSession!, 12, true));

        using var direct = new EHentaiClient(http, http)
        {
            Configuration = new EmakiConfiguration
            {
                Site = GallerySite.ExHentai,
                PreferEHentai = false
            }
        };
        var exDetails = await direct.GetGalleryDetailsAsync(ex);
        await client.VoteTagAsync(ex, exDetails.ApiSession!, "test", true);
        await client.SuggestTagsAsync("query");
        await client.PostCommentAsync(ex, "readback");
        Assert.AreEqual("e-hentai.org,exhentai.org,exhentai.org", string.Join(',', reads));
        CollectionAssert.AreEqual(new[]
        {
            "https://api.e-hentai.org/api.php",
            "https://exhentai.org/api.php",
            "https://exhentai.org/api.php",
            "https://exhentai.org/g/42/0123456789/"
        }, writes);
    }

    [TestMethod]
    public async Task DetailPageExposesTagsCommentsAndOnlyTheSitePopup()
    {
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            Assert.AreEqual("/g/42/0123456789/?hc=1", request.RequestUri!.PathAndQuery);
            return Task.FromResult(Reply(DetailPage));
        }));
        using var client = new EHentaiClient(http, http);
        var details = await client.GetGalleryDetailsAsync(_gallery, true);
        Assert.AreEqual("Gallery & more", details.Title);
        Assert.AreEqual("7 pages", details.Properties["Length"]);
        Assert.AreEqual("Non-H", details.Category);
        Assert.AreEqual(1, details.FavoriteCount);
        Assert.AreEqual(39, details.Parent?.Gid);
        Assert.AreEqual(new DateTime(2026, 10, 25, 1, 5, 0), details.NewerVersions.Single().Added);
        Assert.AreEqual(new GalleryDetailTag("artist", "test name", GalleryTagConfidence.Tentative, -1), details.Tags.Single());
        Assert.AreEqual(123, details.ApiSession!.UserId);
        Assert.AreEqual("/archiver.php?gid=42&token=0123456789&or=1", details.ArchiveUri!.PathAndQuery);
        Assert.IsNull(details.TorrentListUri);
        var comment = details.Comments.Single();
        Assert.AreEqual(12, comment.Id);
        Assert.AreEqual("User", comment.Author);
        Assert.AreEqual(456L, comment.AuthorId);
        Assert.AreEqual(new DateTime(2022, 3, 10, 3, 49, 0), comment.Posted);
        Assert.AreEqual(2, comment.Score);
        Assert.IsTrue(comment.CanEdit);
        Assert.AreEqual("A & B test", comment.Text);
        Assert.Contains("<b>test</b>", comment.Html);
    }

    [TestMethod]
    public async Task SocialApiUsesGalleryCredentialsAndReadsServerResults()
    {
        var methods = new List<string>();
        using var http = new HttpClient(new StubHandler(async (request, token) =>
        {
            if (request.Method == HttpMethod.Get)
                return Reply(DetailPage);
            Assert.AreEqual("https://api.e-hentai.org/api.php", request.RequestUri!.AbsoluteUri);
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var item = json.RootElement;
            var method = item.GetProperty("method").GetString()!;
            methods.Add(method);
            if (method == "tagsuggest")
            {
                Assert.IsFalse(item.TryGetProperty("apikey", out _));
                Assert.AreEqual("apple", item.GetProperty("text").GetString());
                return Reply("""{"tags":{"26":{"ns":"artist","tn":"apples"}}}""");
            }
            Assert.AreEqual(42, item.GetProperty("gid").GetInt64());
            Assert.AreEqual(_gallery.Token, item.GetProperty("token").GetString());
            Assert.AreEqual(123, item.GetProperty("apiuid").GetInt64());
            Assert.AreEqual("testKey", item.GetProperty("apikey").GetString());
            switch (method)
            {
                case "rategallery":
                    Assert.AreEqual(7, item.GetProperty("rating").GetInt32());
                    return Reply("""{"rating_usr":" 3.5 ","rating_cnt":"1,020","rating_avg":3.8}""");
                case "taggallery":
                    Assert.AreEqual("artist:test", item.GetProperty("tags").GetString());
                    Assert.AreEqual(-1, item.GetProperty("vote").GetInt32());
                    return Reply("""{"tagpane":"<div></div>"}""");
                case "votecomment":
                    Assert.AreEqual(12, item.GetProperty("comment_id").GetInt32());
                    Assert.AreEqual(1, item.GetProperty("comment_vote").GetInt32());
                    return Reply("""{"comment_score":"-1,002"}""");
                default:
                    throw new AssertFailedException(method);
            }
        }));
        using var client = new EHentaiClient(http, http);
        var session = (await client.GetGalleryDetailsAsync(_gallery)).ApiSession!;
        Assert.AreEqual(new GalleryRating(3.5, 1020, 3.8), await client.RateGalleryAsync(_gallery, session, 7));
        await client.VoteTagAsync(_gallery, session, "artist:test", false);
        Assert.AreEqual(-1002, await client.VoteCommentAsync(_gallery, session, 12, true));
        Assert.AreEqual(new GalleryTagSuggestion("artist", "apples"), (await client.SuggestTagsAsync("apple")).Single());
        CollectionAssert.AreEqual(new[] { "rategallery", "taggallery", "votecomment", "tagsuggest" }, methods);
    }

    [TestMethod]
    [DataRow("""{"tags":{}}""")]
    [DataRow("""{"tags":[]}""")]
    public async Task SuggestionsAcceptBothEmptyCollections(string body)
    {
        using var http = new HttpClient(new StubHandler((_, _) => Task.FromResult(Reply(body))));
        using var client = new EHentaiClient(http, http);
        Assert.IsEmpty(await client.SuggestTagsAsync("query"));
    }

    [TestMethod]
    [DataRow("""{"tags":[{"ns":"artist","tn":"unexpected"}]}""")]
    [DataRow("""{"tags":{"1":{"ns":"artist","tn":null}}}""")]
    [DataRow("""{}""")]
    public async Task InvalidSuggestionsAreRejected(string body)
    {
        using var http = new HttpClient(new StubHandler((_, _) => Task.FromResult(Reply(body))));
        using var client = new EHentaiClient(http, http);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => client.SuggestTagsAsync("query"));
    }

    [TestMethod]
    [DataRow("""{"rating_cnt":1,"rating_avg":5}""")]
    [DataRow("""{"rating_usr":2.5,"rating_cnt":1,"rating_avg":"NaN"}""")]
    public async Task IncompleteAndNonFiniteRatingsAreRejected(string body)
    {
        using var http = new HttpClient(new StubHandler((request, _) =>
            Task.FromResult(Reply(request.Method == HttpMethod.Get ? DetailPage : body))));
        using var client = new EHentaiClient(http, http);
        var session = (await client.GetGalleryDetailsAsync(_gallery)).ApiSession!;
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => client.RateGalleryAsync(_gallery, session, 5));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CommentsSubmitEncodedFormsThenReloadAllComments(bool edit)
    {
        var posts = 0;
        var reads = 0;
        using var http = new HttpClient(new StubHandler(async (request, token) =>
        {
            if (request.Method == HttpMethod.Post)
            {
                posts++;
                Assert.AreEqual("/g/42/0123456789/", request.RequestUri!.PathAndQuery);
                var fields = HttpUtility.ParseQueryString(await request.Content!.ReadAsStringAsync(token));
                Assert.AreEqual("A & B test", fields[edit ? "commenttext_edit" : "commenttext_new"]);
                Assert.AreEqual(edit ? "12" : null, fields["edit_comment"]);
                return Reply("");
            }
            reads++;
            Assert.AreEqual("?hc=1", request.RequestUri!.Query);
            return Reply(DetailPage);
        }));
        using var client = new EHentaiClient(http, http);
        var comments = edit ? await client.EditCommentAsync(_gallery, 12, "A & B test")
            : await client.PostCommentAsync(_gallery, "A & B test");
        Assert.AreEqual("A & B test", comments.Single().Text);
        Assert.AreEqual(1, posts);
        Assert.AreEqual(1, reads);
    }

    [TestMethod]
    public async Task ApiAndHtmlErrorsReachTheCallerWithoutResubmitting()
    {
        var writes = 0;
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            if (request.Method == HttpMethod.Get)
                return Task.FromResult(Reply(DetailPage));
            writes++;
            return Task.FromResult(Reply(request.RequestUri!.Host.StartsWith("api.", StringComparison.Ordinal)
                ? """{"error":"Vote rejected"}""" : "<p class='br'>Comments are locked.</p>"));
        }));
        using var client = new EHentaiClient(http, http);
        var session = (await client.GetGalleryDetailsAsync(_gallery)).ApiSession!;
        var vote = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => client.VoteTagAsync(_gallery, session, "artist:a", true));
        Assert.Contains("Vote rejected", vote.Message);
        var comment = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => client.PostCommentAsync(_gallery, "test"));
        Assert.Contains("Comments are locked", comment.Message);
        Assert.AreEqual(2, writes);
    }

    private static HttpResponseMessage Reply(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };
}
