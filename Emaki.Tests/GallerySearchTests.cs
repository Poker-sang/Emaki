using System;
using System.Collections.Generic;
using System.IO;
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
}
