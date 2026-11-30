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

    private static string Form(bool saved, int folder = 0)
    {
        var radios = string.Concat(Enumerable.Range(0, 10).Select(i =>
            $"<input type='radio' name='favcat' value='{i}' {(i == folder ? "checked" : "")}>"));
        var remove = saved ? "<input type='radio' name='favcat' value='favdel'>" : "";
        var fields = $"{radios}{remove}<textarea name='favnote'>A &amp; B + 书</textarea>";
        return saved
            ? $"<div id='galpop'><form method='post'>{fields}</form></div>"
            : $"<form id='galpop' method='post'>{fields}</form>";
    }

    private static HttpResponseMessage Html(string html) => new(HttpStatusCode.OK) { Content = new StringContent(html) };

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
}
