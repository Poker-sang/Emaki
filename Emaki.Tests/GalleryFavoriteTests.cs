using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Misaki;

namespace Emaki.Tests;

[TestClass]
public sealed class GalleryFavoriteTests
{
    private static readonly GalleryId _Gallery = new(42, "0123456789");
    private const string PopupPath = "/gallerypopups.php?gid=42&t=0123456789&act=addfav";

    private static string Form(bool saved, int folder = 0, string note = "A & B + 书")
    {
        var radios = string.Concat(Enumerable.Range(0, 10).Select(i =>
            $"<input type='radio' name='favcat' value='{i}' {(i == folder ? "checked" : "")}>"));
        var remove = saved ? "<input type='radio' name='favcat' value='favdel'>" : "";
        var fields = $"{radios}{remove}<textarea name='favnote'>{WebUtility.HtmlEncode(note)}</textarea>";
        return saved
            ? $"<div id='galpop'><form method='post'>{fields}</form></div>"
            : $"<form id='galpop' method='post'>{fields}</form>";
    }

    private static HttpResponseMessage Html(string html) => new(HttpStatusCode.OK) { Content = new StringContent(html) };

    [TestMethod]
    [DataRow("42/0123456789", "exhentai.org")]
    [DataRow("https://e-hentai.org/g/42/0123456789/", "e-hentai.org")]
    public async Task MembershipUsesTheExplicitGallerySiteOrTheClientsDefault(string id, string host)
    {
        var saved = false;
        var posts = 0;
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            Assert.AreEqual(host, request.RequestUri!.Host);
            Assert.AreEqual(PopupPath, request.RequestUri.PathAndQuery);
            if (request.Method == HttpMethod.Post)
            {
                ++posts;
                saved = true;
            }
            return Task.FromResult(Html(Form(saved)));
        }));
        using var client = new EHentaiClient(http, http)
        {
            Configuration = new EmakiConfiguration
            {
                Site = GallerySite.ExHentai
            }
        };
        Assert.IsTrue(await ((IPostFavoriteService) client).PostFavoriteAsync(id, true));
        Assert.AreEqual(1, posts);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ReadsMembershipAndLeavesExistingCategoryAndNoteAlone(bool saved)
    {
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            Assert.AreEqual(HttpMethod.Get, request.Method);
            Assert.AreEqual(PopupPath, request.RequestUri!.PathAndQuery);
            return Task.FromResult(Html(Form(saved, saved ? 7 : 0)));
        }));
        using var client = new EHentaiClient(http, http);
        Assert.AreEqual(saved, await client.GetFavoriteAsync(_Gallery));
        Assert.AreEqual(saved, await ((IPostFavoriteService) client).PostFavoriteAsync(_Gallery.ToString(), saved));
    }

    [TestMethod]
    [DataRow(true, true)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(false, false)]
    public async Task ReturnsActualStateAfterAnUpdate(bool desired, bool serverApplies)
    {
        var saved = !desired;
        var methods = new List<HttpMethod>();
        using var http = new HttpClient(new StubHandler(async (request, token) =>
        {
            methods.Add(request.Method);
            Assert.AreEqual(PopupPath, request.RequestUri!.PathAndQuery);
            if (request.Method == HttpMethod.Get)
                return Html(Form(saved));
            Assert.AreEqual(HttpMethod.Post, request.Method);
            Assert.AreEqual("application/x-www-form-urlencoded", request.Content!.Headers.ContentType!.MediaType);
            var data = await request.Content.ReadAsStringAsync(token);
            var fields = data.Split('&').Select(field => field.Split('=')).ToDictionary(pair => pair[0], pair => WebUtility.UrlDecode(pair[1]));
            Assert.AreEqual(desired ? "0" : "favdel", fields["favcat"]);
            Assert.AreEqual(desired ? "Add to Favorites" : "Apply Changes", fields["apply"]);
            Assert.AreEqual("A & B + 书", fields["favnote"]);
            Assert.AreEqual("1", fields["update"]);
            if (serverApplies)
                saved = desired;
            return Html("<script>window.close()</script>");
        }));
        using var client = new EHentaiClient(http, http);
        Assert.AreEqual(serverApplies ? desired : !desired, await client.PostFavoriteAsync(_Gallery.ToString(), desired));
        CollectionAssert.AreEqual(new[] { HttpMethod.Get, HttpMethod.Post, HttpMethod.Get }, methods);
    }

    [TestMethod]
    public async Task RejectsLoginAndUnrecognizedResponsesBeforeAnyChange()
    {
        var html = """<form><p>This page requires you to log on.</p><input type="password" name="PassWord"></form>""";
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            Assert.AreEqual(HttpMethod.Get, request.Method);
            return Task.FromResult(Html(html));
        }));
        using var client = new EHentaiClient(http, http);
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => client.PostFavoriteAsync(_Gallery.ToString(), false));
        html = """<form id="galpop"><input type="radio" name="favcat" value="0" checked></form>""";
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => client.PostFavoriteAsync(_Gallery.ToString(), true));
    }

    [TestMethod]
    public async Task MovesAMembershipWithoutLosingItsNoteAndCanClearTheNoteAndRemoveIt()
    {
        var saved = true;
        var folder = 2;
        var note = "原稿 + A&B";
        var updates = 0;
        using var http = new HttpClient(new StubHandler(async (request, token) =>
        {
            if (request.Method == HttpMethod.Get)
                return Html(Form(saved, folder, note));
            Assert.AreEqual(HttpMethod.Post, request.Method);
            ++updates;
            var body = await request.Content!.ReadAsStringAsync(token);
            var fields = body.Split('&').Select(field => field.Split('='))
                .ToDictionary(pair => pair[0], pair => WebUtility.UrlDecode(pair[1]));
            Assert.AreEqual(updates == 3 ? "favdel" : "7", fields["favcat"]);
            Assert.AreEqual(updates == 1 ? note : "", fields["favnote"]);
            saved = fields["favcat"] != "favdel";
            folder = saved ? int.Parse(fields["favcat"]) : 0;
            note = fields["favnote"];
            return Html("<script>window.close()</script>");
        }));
        using var client = new EHentaiClient(http, http);
        Assert.AreEqual(new GalleryFavorite(true, 7, note), await client.SetFavoriteEntryAsync(_Gallery, 7));
        Assert.AreEqual(new GalleryFavorite(true, 7, ""), await client.SetFavoriteEntryAsync(_Gallery, 7, ""));
        Assert.AreEqual(new GalleryFavorite(true, 7, ""), await client.SetFavoriteEntryAsync(_Gallery, 7, ""));
        Assert.IsFalse((await client.RemoveFavoriteEntryAsync(_Gallery)).IsFavorite);
        Assert.IsFalse((await client.RemoveFavoriteEntryAsync(_Gallery)).IsFavorite);
        Assert.AreEqual(3, updates);
    }

    [TestMethod]
    [DataRow(GallerySite.EHentai, "e-hentai.org")]
    [DataRow(GallerySite.ExHentai, "exhentai.org")]
    public async Task ReadsTenNamedFoldersAndExcludesTheAggregateCounter(GallerySite site, string host)
    {
        var folders = string.Concat(Enumerable.Range(0, 10).Select(index =>
            $"<div class='fp'><div>{(index is 0 ? "1,023" : "0")}</div><div style='color:red'></div><div>A &amp; B {index}</div></div>"));
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            Assert.AreEqual("/favorites.php", request.RequestUri!.PathAndQuery);
            Assert.AreEqual(host, request.RequestUri.Host);
            return Task.FromResult(Html($"<div class='nosel'>{folders}<div class='fp'><div>1023</div><div>All</div></div></div>"));
        }));
        using var client = new EHentaiClient(http, http)
        {
            Configuration = new EmakiConfiguration
            {
                Site = site
            }
        };
        var result = await client.GetFavoriteFoldersAsync();
        Assert.AreEqual(10, result.Count);
        Assert.AreEqual(new FavoriteFolder(0, "A & B 0", 1023), result[0]);
        Assert.AreEqual(new FavoriteFolder(9, "A & B 9", 0), result[9]);
    }

    [TestMethod]
    [DataRow(FavoriteSortOrder.PublishedTime, "fs_p", GallerySite.EHentai, "e-hentai.org")]
    [DataRow(FavoriteSortOrder.FavoritedTime, "fs_f", GallerySite.ExHentai, "exhentai.org")]
    public async Task ChangesFavoriteSortAndReturnsTheSiteSelection(FavoriteSortOrder order, string option, GallerySite site, string host)
    {
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            Assert.AreEqual($"/favorites.php?inline_set={option}", request.RequestUri!.PathAndQuery);
            Assert.AreEqual(host, request.RequestUri.Host);
            return Task.FromResult(Html("""
                <div class='searchnav'><div><select><option>Published Time</option>
                <option selected>Favorited Time</option></select></div></div>
                """));
        }));
        using var client = new EHentaiClient(http, http)
        {
            Configuration = new EmakiConfiguration
            {
                Site = site
            }
        };
        Assert.AreEqual(FavoriteSortOrder.FavoritedTime, await client.SetFavoriteSortAsync(order));
    }
}
