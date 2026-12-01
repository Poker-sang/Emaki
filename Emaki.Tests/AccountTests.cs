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
using HtmlAgilityPack;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Emaki.Tests;

[TestClass]
public sealed class AccountTests
{
    [TestMethod]
    public async Task SiteProfileCreationUsesTheCurrentProfileAndConfirmsTheNewProfile()
    {
        const string fields = """
            <label><input checked>Compact</label>
            <input id="tl_1" checked>
            <div id="trsel"><label><input checked>6</label></div>
            <div id="tssel"><label><input checked>Large</label></div>
            """;
        var requests = 0;
        using var http = new HttpClient(new StubHandler(async (request, token) =>
        {
            Assert.AreEqual("/uconfig.php", request.RequestUri!.AbsolutePath);
            var options = "<option value='4' selected>Current</option>";
            if (request.Method == HttpMethod.Post)
            {
                var form = HttpUtility.ParseQueryString(await request.Content!.ReadAsStringAsync(token));
                Assert.AreEqual("4", form["profile_set"]);
                Assert.AreEqual("create", form["profile_action"]);
                Assert.AreEqual("Reader + books", form["profile_name"]);
                options += "<option value='5'>Reader + books</option>";
            }
            ++requests;
            return Html($"<form id='profile_form'><select>{options}</select></form>{fields}");
        }));
        using var client = new EHentaiClient(http, http);
        var settings = await client.CreateSiteProfileAsync("Reader + books");
        Assert.AreEqual(2, requests);
        Assert.AreEqual(5, settings.Profiles.Last().Id);
        Assert.IsTrue(settings.PreferJapaneseTitles);
        Assert.AreEqual("Compact", settings.ListLayout);
        Assert.AreEqual("Large", settings.ThumbnailSize);
        Assert.AreEqual(6, settings.ThumbnailRows);
    }

    [TestMethod]
    public async Task ExSettingsWriteUsesOnlyExAndQuotaUsesTheSharedAccountHost()
    {
        var writes = 0;
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/home.php")
            {
                Assert.AreEqual("e-hentai.org", request.RequestUri.Host);
                return Task.FromResult(Html("<div class='homebox'>Account home</div>"));
            }
            Assert.AreEqual("https://exhentai.org/uconfig.php", request.RequestUri.AbsoluteUri);
            var options = "<option value='1'>Default</option>";
            if (request.Method == HttpMethod.Post)
            {
                ++writes;
                options += "<option value='2'>Second</option>";
            }
            return Task.FromResult(Html($"<form id='profile_form'><select>{options}</select></form>"));
        }));
        using var client = new EHentaiClient(http, http)
        {
            Configuration = new EmakiConfiguration
            {
                Site = GallerySite.ExHentai
            }
        };
        var settings = await client.CreateSiteProfileAsync("Second");
        Assert.AreEqual(2, settings.Profiles.Count);
        Assert.AreEqual(1, writes);
        Assert.IsFalse((await client.GetImageQuotaAsync()).CanReset);
    }

    [TestMethod]
    public async Task ReadsQuotaWithoutSpendingAndParsesAbbreviatedExchangeBalances()
    {
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            Assert.AreEqual(HttpMethod.Get, request.Method);
            var content = request.RequestUri!.AbsolutePath switch
            {
                "/home.php" => """
                    <div class="homebox"><h2>Image Limits</h2>
                    <p><strong>1,100</strong> of <strong>5,000</strong></p><p><strong>1,250</strong> GP.</p>
                    <form><input name="reset_imagelimit" value="Reset Quota"></form></div>
                    """,
                "/exchange.php" => """
                    <div><form id="buyform"></form></div><p>Available: 1.5k Credits</p>
                    <div><form id="sellform"></form></div><p>Available: 12,300 GP</p>
                    """,
                "/hathperks.php" => "<div>You currently have 10 Hath</div>",
                _ => throw new AssertFailedException()
            };
            return Task.FromResult(Html(content));
        }));
        using var client = new EHentaiClient(http, http);
        var quota = await client.GetImageQuotaAsync();
        Assert.AreEqual(new ImageQuota(1100, 5000, 1250, true), quota);
        var balance = await client.GetAccountBalanceAsync();
        Assert.AreEqual(new AccountBalance(1500, 12300, 10), balance);
    }

    [TestMethod]
    public async Task UserTagFormsUseTheChosenSetAndMatchTheSiteProtocol()
    {
        const string selector = """
            <div id="tagset_outer"><select><option value="1">First</option>
            <option value="2" selected>Second</option></select></div>
            <input id="tagset_enable" checked><input id="tagcolor" value="#0011aa">
            <script>var apiuid = 123; var apikey = "test-key";</script>
            """;
        const string row = """
            <div id="usertag_19"><a id="tagpreview_19" title="artist:one &amp; two"></a>
            <input id="tagwatch_19" checked><input id="taghide_19">
            <input id="tagcolor_19" value=""><input id="tagweight_19" value="-1"></div>
            """;
        var operations = new List<string>();
        using var http = new HttpClient(new StubHandler(async (request, token) =>
        {
            if (request.RequestUri!.AbsolutePath == "/api.php")
            {
                using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                var fields = json.RootElement;
                operations.Add(fields.GetProperty("method").GetString()!);
                Assert.AreEqual("test-key", fields.GetProperty("apikey").GetString());
                Assert.AreEqual("11", fields.GetProperty("tagweight").GetString());
                Assert.AreEqual(1, fields.GetProperty("taghide").GetInt32());
                return Html("{}");
            }
            Assert.AreEqual("/mytags?tagset=2", request.RequestUri.PathAndQuery);
            if (request.Method == HttpMethod.Get)
            {
                operations.Add("read");
                var updated = row.Replace("id=\"taghide_19\"", "id=\"taghide_19\" checked").Replace("value=\"-1\"", "value=\"11\"");
                return Html($"{selector}<div id='usertags_outer'>{updated}</div>");
            }
            var form = HttpUtility.ParseQueryString(await request.Content!.ReadAsStringAsync(token));
            var action = form["usertag_action"] ?? form["tagset_action"];
            operations.Add(action!);
            var rows = row;
            switch (action)
            {
                case "add":
                    Assert.AreEqual("artist:one & two", form["tagname_new"]);
                    Assert.AreEqual("on", form["tagwatch_new"]);
                    Assert.IsNull(form["taghide_new"]);
                    break;
                case "mass":
                    Assert.AreEqual("19", form["modify_usertags[]"]);
                    Assert.AreEqual("", form["tagname_new"]);
                    Assert.AreEqual("", form["tagcolor_new"]);
                    Assert.AreEqual("0", form["usertag_target"]);
                    Assert.AreEqual("10", form["tagweight_new"]);
                    rows = "";
                    break;
                case "update":
                    Assert.AreEqual("on", form["tagset_enable"]);
                    Assert.AreEqual("Second", form["tagset_name"]);
                    Assert.AreEqual("#0011AA", form["tagset_color"]);
                    break;
                default:
                    Assert.Fail();
                    break;
            }
            return Html($"{selector}<div id='usertags_outer'>{rows}</div>");
        }));
        using var client = new EHentaiClient(http, http);
        var options = new UserTagOptions(true, false, -1);
        var set = await client.AddUserTagAsync(2, "artist:one & two", options);
        var tag = set.Tags.Single();
        Assert.AreEqual("artist:one & two", tag.Name);
        Assert.AreEqual(options, tag.Options);
        Assert.AreEqual(123, set.Session!.UserId);
        await client.UpdateUserTagAsync(set, tag.Id, options with { Hidden = true, Weight = 11 });
        Assert.IsEmpty((await client.RemoveUserTagAsync(2, tag.Id)).Tags);
        Assert.IsTrue((await client.UpdateUserTagSetAsync(2, "Second", true, "0011aa")).Enabled);
        CollectionAssert.AreEqual(new[] { "add", "setusertag", "read", "mass", "update" }, operations);
    }

    [TestMethod]
    public async Task AccountReadsRejectASignInRedirectOrUnrecognizedPage()
    {
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            var response = Html("<html></html>");
            if (request.RequestUri!.AbsolutePath == "/mytags")
                response.RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://e-hentai.org/bounce_login.php");
            return Task.FromResult(response);
        }));
        using var client = new EHentaiClient(http, http);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => client.GetUserTagSetAsync());
        await Assert.ThrowsAsync<InvalidDataException>(() => client.GetImageQuotaAsync());
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task LoginPostsToTheForumOnceAndRequiresGalleryScopedCookies(bool galleryCookies)
    {
        var cookies = new CookieContainer();
        var calls = 0;
        using var http = new HttpClient(new StubHandler(async (request, token) =>
        {
            ++calls;
            Assert.AreEqual(HttpMethod.Post, request.Method);
            Assert.AreEqual("https://forums.e-hentai.org/index.php?act=Login&CODE=01", request.RequestUri!.AbsoluteUri);
            var form = HttpUtility.ParseQueryString(await request.Content!.ReadAsStringAsync(token));
            Assert.AreEqual("test-user", form["UserName"]);
            Assert.AreEqual("mock&+pass", form["PassWord"]);
            Assert.AreEqual("365", form["CookieDate"]);
            Assert.AreEqual("", form["b"]);
            Assert.AreEqual("", form["bt"]);
            Assert.AreEqual("https://forums.e-hentai.org/index.php?", form["referer"]);
            var scope = galleryCookies ? ".e-hentai.org" : "forums.e-hentai.org";
            cookies.Add(new Cookie("ipb_member_id", "25", "/", scope));
            cookies.Add(new Cookie("ipb_pass_hash", "fixture", "/", scope));
            var response = new HttpResponseMessage(HttpStatusCode.Found);
            response.Headers.Location = new Uri("https://example.org/");
            return response;
        }));
        var login = EHentaiClient.SignInAsync(http, cookies, "test-user", "mock&+pass", CancellationToken.None);
        if (galleryCookies)
            await login;
        else
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => login);
        Assert.AreEqual(1, calls);
    }

    [TestMethod]
    public async Task QuotaUsesTheSitesResetButtonAndIndependentUsageAndCostFields()
    {
        var page = """
            <div class='stuffbox'><div class='homebox'><h2>Viewing limits</h2>
            <p><strong>10</strong><strong>3</strong><strong>5,000</strong></p>
            <p>Reset for <strong>15</strong> GP</p><form><p><input value='Reset Quota'></p></form></div></div>
            """;
        using var http = new HttpClient(new StubHandler((_, _) => Task.FromResult(Html(page))));
        using var client = new EHentaiClient(http, http);
        Assert.AreEqual(new ImageQuota(10, 5000, 15, true), await client.GetImageQuotaAsync());
        page = "<div class='homebox'><h2>Image limits</h2><p>No viewing statistics</p></div>";
        Assert.AreEqual(new ImageQuota(null, null, null, false), await client.GetImageQuotaAsync());
    }

    [TestMethod]
    public async Task MyTagsRejectsUnconfirmedWritesAndAnotherSelectedSet()
    {
        var page = """
            <div id='tagset_outer'><select><option value='1'>First</option><option value='2'>Second</option></select></div>
            <input id='tagset_enable' checked><input id='tagcolor' value='#ccccee'>
            <div id='usertags_outer'><div id='usertag_19'><a id='tagpreview_19' title='artist:existing'></a>
            <input id='tagweight_19' value='10'></div></div><script>var apiuid=12; var apikey="fixture";</script>
            """;
        using var http = new HttpClient(new StubHandler((request, _) =>
            Task.FromResult(Html(request.RequestUri!.AbsolutePath == "/api.php" ? "{}" : page))));
        using var client = new EHentaiClient(http, http);
        var options = new UserTagOptions(false, true, 10);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => client.GetUserTagSetAsync(2));
        var existing = await client.GetUserTagSetAsync();
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => client.AddUserTagAsync(1, "artist:missing", options));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => client.UpdateUserTagAsync(existing, 19, options));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => client.UpdateUserTagSetAsync(1, "First", true, "#112233"));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => client.RemoveUserTagAsync(1, 19));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.AddUserTagAsync(1, "a", options with { Color = "#xyz" }));
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => client.AddUserTagAsync(1, "a", options with { Weight = -100 }));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.UpdateUserTagAsync(existing, 25, options));
    }

    [TestMethod]
    public void MyTagsCanUseTheGallerySessionMemberIdWhenOnlyTheKeyIsEmbedded()
    {
        var cookies = new CookieContainer();
        cookies.Add(new Cookie("ipb_member_id", "987", "/", ".e-hentai.org"));
        var doc = new HtmlDocument();
        doc.LoadHtml("""
            <div id='tagset_outer'><select><option value='1'>First</option></select></div>
            <div id='usertags_outer'></div><script>var apikey="fixture";</script>
            """);
        using var client = new EHentaiClient(cookies);
        Assert.AreEqual(987, client.ReadUserTagSet(doc, 1).Session!.UserId);
    }

    [TestMethod]
    public async Task RedirectedMyTagsWriteFetchesTheSetWithoutRepeatingTheMutation()
    {
        var requests = new List<HttpMethod>();
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            requests.Add(request.Method);
            Assert.AreEqual("/mytags?tagset=2", request.RequestUri!.PathAndQuery);
            if (request.Method == HttpMethod.Post)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("/mytags?tagset=2", UriKind.Relative);
                return Task.FromResult(redirect);
            }
            return Task.FromResult(Html("""
                <div id='tagset_outer'><select><option value='2'>Second</option></select></div>
                <div id='usertags_outer'></div>
                """));
        }));
        using var client = new EHentaiClient(http, http);
        var set = await client.RemoveUserTagAsync(2, 19);
        Assert.IsEmpty(set.Tags);
        CollectionAssert.AreEqual(new[] { HttpMethod.Post, HttpMethod.Get }, requests);
    }

    private static HttpResponseMessage Html(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body)
    };
}
