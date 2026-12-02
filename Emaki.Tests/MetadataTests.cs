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
using Misaki;

namespace Emaki.Tests;

[TestClass]
public sealed class MetadataTests
{
    [TestMethod]
    public async Task SharedMetadataApiPreservesTheSiteOfEachInput()
    {
        using var http = new HttpClient(new StubHandler(async (request, token) =>
        {
            Assert.AreEqual("https://api.e-hentai.org/api.php", request.RequestUri!.AbsoluteUri);
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            return JsonResponse(json.RootElement.GetProperty("method").GetString() == "gdata"
                ? """{"gmetadata":[{"gid":42,"token":"0123456789","title":"Sample","filecount":1}]}"""
                : """{"tokenlist":[{"gid":42,"token":"0123456789"}]}""");
        }));
        using var client = new EHentaiClient(http, http)
        {
            Configuration = new EmakiConfiguration
            {
                Site = GallerySite.ExHentai
            }
        };
        var eh = new GalleryId(42, "0123456789");
        var ex = new GalleryId(42, "0123456789", GallerySite.ExHentai);
        var galleries = await client.GetGalleriesAsync([ex, eh, ex]);
        CollectionAssert.AreEqual(new[] { ex, eh, ex }, galleries.Select(g => g.Identifier).ToArray());
        Assert.AreSame(galleries[0], galleries[2]);
        var ids = await client.ResolveGalleryIdsAsync([
            new Uri("https://exhentai.org/s/aaaaaaaaaa/42-1"),
            new Uri("https://e-hentai.org/s/aaaaaaaaaa/42-1")
        ]);
        CollectionAssert.AreEqual(new[] { ex, eh }, ids.ToArray());
    }

    [TestMethod]
    public async Task TokenRequestsBatchDistinctReaderLinksAndPreserveRepetitions()
    {
        var sizes = new List<int>();
        using var http = new HttpClient(new StubHandler(async (request, token) =>
        {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.AreEqual("gtoken", json.RootElement.GetProperty("method").GetString());
            var pages = json.RootElement.GetProperty("pagelist").EnumerateArray().ToArray();
            sizes.Add(pages.Length);
            var entries = pages.Select(page => page[0].GetInt64()).Distinct().Reverse().Select(gid => $$"""
                {"gid":{{gid}},"token":"000000001a"}
                """);
            return JsonResponse("{\"tokenlist\":[" + string.Join(',', entries) + "]}");
        }));
        using var client = new EHentaiClient(http, http);
        var uris = Enumerable.Range(1, 25).Select(n => new Uri($"https://e-hentai.org/s/0123456789/{n}-1")).ToList();
        uris.Insert(1, new Uri("https://e-hentai.org/s/0123456788/1-2"));
        uris.Add(new Uri("https://e-hentai.org/s/0123456789/1-1?nl=retry"));

        var ids = await client.ResolveGalleryIdsAsync(uris);

        CollectionAssert.AreEqual(new[] { 25, 1 }, sizes);
        CollectionAssert.AreEqual(new long[] { 1, 1 }.Concat(Enumerable.Range(2, 24).Select(n => (long) n)).Append(1L).ToArray(),
            ids.Select(id => id.Gid).ToArray());
        Assert.IsTrue(ids.All(id => id.Token is "000000001a"));
    }

    [TestMethod]
    [DataRow("""{"tokenlist":[]}""")]
    [DataRow("""{"tokenlist":[null]}""")]
    [DataRow("""{"tokenlist":[{"gid":42}]}""")]
    [DataRow("""{"tokenlist":[{"gid":43,"token":"0123456789"}]}""")]
    [DataRow("""{"tokenlist":[{"gid":42,"error":"File not found"}]}""")]
    public async Task InvalidGalleryTokenResultsAreReported(string response)
    {
        using var http = new HttpClient(new StubHandler((_, _) => Task.FromResult(JsonResponse(response))));
        using var client = new EHentaiClient(http, http);

        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            client.ResolveGalleryIdsAsync([new Uri("https://e-hentai.org/s/aaaaaaaaaa/42-1")]));
    }

    [TestMethod]
    public async Task MetadataAndTokenCallsShareACancellableRequestLimit()
    {
        var requests = 0;
        using var http = new HttpClient(new StubHandler((_, _) =>
        {
            ++requests;
            return Task.FromResult(JsonResponse("""{"tokenlist":[{"gid":42,"token":"0123456789"}]}"""));
        }));
        using var client = new EHentaiClient(http, http);
        var uri = new Uri("https://e-hentai.org/s/aaaaaaaaaa/42-1");
        for (var i = 0; i < 4; ++i)
            _ = await client.ResolveGalleryIdAsync(uri);

        using var cancellation = new CancellationTokenSource();
        var metadata = client.GetGalleryAsync(new GalleryId(42, "0123456789"), cancellation.Token);
        await cancellation.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => metadata);
        Assert.AreEqual(4, requests);
    }

    [TestMethod]
    public async Task BatchDeduplicatesAndPreservesInputOrderAcrossRequests()
    {
        var batchSizes = new List<int>();
        using var http = new HttpClient(new StubHandler(async (request, token) =>
        {
            Assert.AreEqual(HttpMethod.Post, request.Method);
            Assert.AreEqual("https://api.e-hentai.org/api.php", request.RequestUri!.AbsoluteUri);
            Assert.AreEqual("application/json", request.Content!.Headers.ContentType!.MediaType);
            Assert.IsGreaterThan(0L, request.Content.Headers.ContentLength ?? 0);
            using var json = JsonDocument.Parse(await request.Content.ReadAsStringAsync(token));
            Assert.AreEqual("gdata", json.RootElement.GetProperty("method").GetString());
            Assert.AreEqual(1, json.RootElement.GetProperty("namespace").GetInt32());
            var ids = json.RootElement.GetProperty("gidlist").EnumerateArray().ToArray();
            batchSizes.Add(ids.Length);
            var entries = ids.Reverse().Select(id => $$"""
                {"gid":{{id[0].GetInt64()}},"token":"{{id[1].GetString()}}","title":"Gallery","filecount":"1"}
                """);
            return JsonResponse("{\"gmetadata\":[" + string.Join(',', entries) + "]}");
        }));
        using var client = new EHentaiClient(http, http);
        var ids = Enumerable.Range(1, 26).Select(gid => new GalleryId(gid, "0123456789")).ToList();
        ids.Add(ids[0]);

        var result = await client.GetGalleriesAsync(ids);

        CollectionAssert.AreEqual(new[] { 25, 1 }, batchSizes);
        CollectionAssert.AreEqual(ids.Select(id => id.Gid).ToArray(), result.Select(item => item.Gid).ToArray());
        Assert.AreSame(result[0], result[^1]);
    }

    [TestMethod]
    public async Task ResolvesReaderLinkAndOpensTheSameGalleryThroughMisaki()
    {
        using var http = new HttpClient(new StubHandler(async (request, token) =>
        {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var root = json.RootElement;
            if (root.GetProperty("method").GetString() == "gtoken")
            {
                var tuple = root.GetProperty("pagelist")[0];
                Assert.AreEqual(12L, tuple[0].GetInt64());
                Assert.AreEqual("abcde12345", tuple[1].GetString());
                Assert.AreEqual(3, tuple[2].GetInt32());
                return JsonResponse("""{"tokenlist":[{"gid":12,"token":"0123456789"}]}""");
            }
            return JsonResponse("""{"gmetadata":[{"gid":12,"token":"0123456789","title":"Gallery","filecount":"3"}]}""");
        }));
        using var client = new EHentaiClient(http, http);
        var id = await client.ResolveGalleryIdAsync(new Uri("https://e-hentai.org/s/abcde12345/12-3"));

        var gallery = await ((IGetArtworkService) client).GetArtworkAsync(id.ToString());
        Assert.AreEqual(id, GalleryId.Parse(gallery.WebsiteUri.AbsoluteUri));
        Assert.AreEqual(EHentaiClient.PlatformKey, gallery.Platform);
        Assert.AreEqual(3, ((IPagedArtwork) gallery).PageCount);
    }

    [TestMethod]
    [DataRow("""{"error":"temporarily unavailable"}""", "temporarily unavailable")]
    [DataRow("""{"error":null}""", "null error message")]
    [DataRow("""{"gmetadata":[{"gid":12,"error":"invalid token"}]}""", "invalid token")]
    [DataRow("""{"gmetadata":[]}""", "omitted")]
    public async Task MetadataErrorsDoNotReturnAnEmptyGallery(string response, string message)
    {
        using var http = new HttpClient(new StubHandler((_, _) => Task.FromResult(JsonResponse(response))));
        using var client = new EHentaiClient(http, http);
        var exception = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => client.GetGalleryAsync(new GalleryId(12, "0123456789")));
        StringAssert.Contains(exception.Message, message);
    }

    [TestMethod]
    public async Task MetadataEntryErrorsKeepTheirGalleryNumberInMixedBatches()
    {
        const string response = """
            {
                "gmetadata": [
                    {"gid":42,"token":"0123456789","extra":{"error":"unrelated"},"title":"Gallery","filecount":"1"},
                    {"extra":[{"gid":99}],"error":"Invalid token","gid":43}
                ]
            }
            """;
        using var http = new HttpClient(new StubHandler((_, _) => Task.FromResult(JsonResponse(response))));
        using var client = new EHentaiClient(http, http);
        var ids = new[] { new GalleryId(42, "0123456789"), new GalleryId(43, "0123456789") };

        var error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => client.GetGalleriesAsync(ids));

        StringAssert.Contains(error.Message, "43");
        StringAssert.Contains(error.Message, "Invalid token");
    }

    [TestMethod]
    public async Task ReadsMetadataEntriesAcrossMultipleJsonBuffers()
    {
        var title = new string('x', 32 * 1024);
        var response = $$"""
            {"gmetadata":[
                {"gid":42,"token":"0123456789","tags":["language:japanese"],"title":"First","filecount":1},
                {"gid":43,"token":"0123456789","title":"{{title}}","filecount":2}
            ]}
            """;
        using var http = new HttpClient(new StubHandler((_, _) => Task.FromResult(JsonResponse(response))));
        using var client = new EHentaiClient(http, http);
        var galleries = await client.GetGalleriesAsync([new GalleryId(42, "0123456789"), new GalleryId(43, "0123456789")]);

        Assert.AreEqual("First", galleries[0].Title);
        Assert.AreEqual(title, galleries[1].Title);
    }

    [TestMethod]
    public async Task SuccessfulMetadataRequiresTheGalleryFields()
    {
        const string response = """{"gmetadata":[{"gid":42,"token":"0123456789","title":"Gallery"}]}""";
        using var http = new HttpClient(new StubHandler((_, _) => Task.FromResult(JsonResponse(response))));
        using var client = new EHentaiClient(http, http);

        var error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            client.GetGalleryAsync(new GalleryId(42, "0123456789")));

        Assert.IsInstanceOfType<JsonException>(error.InnerException);
    }

    [TestMethod]
    [DataRow("42/ABCDEF0123")]
    [DataRow("https://e-hentai.org/g/42/abcdef0123/?p=1#section")]
    [DataRow("http://e-hentai.org/g/42/abcdef0123")]
    public void GalleryIdentifiersRoundTrip(string value) =>
        Assert.AreEqual("42/abcdef0123", GalleryId.Parse(value).ToString());

    [TestMethod]
    [DataRow("42")]
    [DataRow("42/abcdef0123/other")]
    [DataRow("0/abcdef0123")]
    [DataRow("42/bad")]
    [DataRow("https://other.example/g/42/abcdef0123/")]
    [DataRow("https://name@e-hentai.org/g/42/abcdef0123/")]
    public void MalformedGalleryIdentifiersAreRejected(string value) =>
        Assert.IsFalse(GalleryId.TryParse(value, out _));

    private static HttpResponseMessage JsonResponse(string value) =>
        new(HttpStatusCode.OK) { Content = new StringContent(value, Encoding.UTF8, "application/json") };
}
