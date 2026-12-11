using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Emaki.TagTranslation;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Emaki.Tests;

[TestClass]
public sealed class TagDatabaseStoreTests
{
    private const string FirstRevision = "1111111111111111111111111111111111111111";
    private const string SecondRevision = "2222222222222222222222222222222222222222";
    private readonly DirectoryInfo _cache = Directory.CreateTempSubdirectory("emaki-tag-store-");

    [TestCleanup]
    public void DeleteCache() => _cache.Delete(true);

    [TestMethod]
    public async Task CachedDatabaseOpensOfflineAndUnchangedRevisionSkipsTheDownload()
    {
        var requests = new List<string>();
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            var file = request.RequestUri!.Segments[^1];
            requests.Add(file);
            return Task.FromResult(file is "sha" ? Revision(FirstRevision) : Release(FirstRevision, "日语"));
        }));
        var store = new TagDatabaseStore(http, _cache.FullName);
        var first = await store.OpenAsync();
        Assert.AreSame(first, await store.OpenAsync());
        Assert.AreSame(first, await store.UpdateAsync());
        CollectionAssert.AreEqual(new[] { "db.text.json.gz", "sha" }, requests);

        using var offline = OfflineClient();
        var reopened = await new TagDatabaseStore(offline, _cache.FullName).OpenAsync();
        Assert.AreEqual("日语", reopened.Find("language", "japanese")?.TranslatedName);
    }

    [TestMethod]
    [DataRow(HttpRequestError.SecureConnectionError)]
    [DataRow(HttpRequestError.NameResolutionError)]
    [DataRow(HttpRequestError.ConnectionError)]
    public async Task RawConnectionFailuresReadTheSameFilesFromGitHubContents(HttpRequestError error)
    {
        var files = new List<string>();
        var rawRequests = 0;
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            var uri = request.RequestUri!;
            var file = uri.Segments[^1];
            if (uri.Host is "raw.githubusercontent.com")
            {
                ++rawRequests;
                Assert.AreEqual(0, request.Headers.Accept.Count);
                throw new HttpRequestException(error);
            }

            Assert.AreEqual($"https://api.github.com/repos/EhTagTranslation/DatabaseReleases/contents/{file}?ref=master", uri.AbsoluteUri);
            Assert.AreEqual("application/vnd.github.raw+json", request.Headers.Accept.ToString());
            Assert.AreNotEqual(0, request.Headers.UserAgent.Count);
            files.Add(file);
            return Task.FromResult(file is "sha" ? Revision(FirstRevision) : Release(FirstRevision, "日语"));
        }));
        var store = new TagDatabaseStore(http, _cache.FullName);
        var first = await store.OpenAsync();
        Assert.AreEqual("日语", first.Find("language", "japanese")?.TranslatedName);
        Assert.AreSame(first, await store.UpdateAsync());
        Assert.AreEqual(2, rawRequests);
        CollectionAssert.AreEqual(new[] { "db.text.json.gz", "sha" }, files);
    }

    [TestMethod]
    public async Task RawHttpErrorsPreserveTheStatusWithoutTryingAnotherHost()
    {
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            Assert.AreEqual("raw.githubusercontent.com", request.RequestUri!.Host);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
        }));
        var store = new TagDatabaseStore(http, _cache.FullName);
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => store.OpenAsync());
        Assert.AreEqual(HttpStatusCode.Forbidden, error.StatusCode);
    }

    [TestMethod]
    public async Task ChangedRevisionReplacesTheDiskCacheAfterValidation()
    {
        var downloads = 0;
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            if (request.RequestUri!.Segments[^1] is "sha")
                return Task.FromResult(Revision(SecondRevision));

            var release = ++downloads is 1 ? Release(FirstRevision, "旧") : Release(SecondRevision, "新");
            return Task.FromResult(release);
        }));
        var store = new TagDatabaseStore(http, _cache.FullName);

        var previous = await store.OpenAsync();
        var updated = await store.UpdateAsync();
        Assert.AreSame(updated, await store.OpenAsync());
        Assert.AreSame(updated, await store.UpdateAsync());
        Assert.AreEqual(2, downloads);
        Assert.AreEqual("旧", previous.Find("language", "japanese")?.TranslatedName);
        Assert.AreEqual("新", updated.Find("language", "japanese")?.TranslatedName);

        using var offline = OfflineClient();
        var reopened = await new TagDatabaseStore(offline, _cache.FullName).OpenAsync();
        Assert.AreEqual("新", reopened.Find("language", "japanese")?.TranslatedName);
    }

    [TestMethod]
    [DataRow("invalid revision")]
    [DataRow("mismatched release")]
    [DataRow("invalid gzip")]
    public async Task InvalidUpdateKeepsThePreviousReleaseAndAllowsRetry(string failure)
    {
        var downloads = 0;
        var retry = false;
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            if (request.RequestUri!.Segments[^1] is "sha")
                return Task.FromResult(Revision(!retry && failure is "invalid revision" ? "invalid" : SecondRevision));
            if (++downloads is 1 || !retry && failure is "mismatched release")
                return Task.FromResult(Release(FirstRevision, "旧"));
            if (!retry)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("broken")
                });
            return Task.FromResult(Release(SecondRevision, "新"));
        }));
        var store = new TagDatabaseStore(http, _cache.FullName);
        var previous = await store.OpenAsync();
        await Assert.ThrowsAsync<InvalidDataException>(() => store.UpdateAsync());
        Assert.AreSame(previous, await store.OpenAsync());
        Assert.HasCount(1, _cache.GetFiles());

        using var offline = OfflineClient();
        var reopened = await new TagDatabaseStore(offline, _cache.FullName).OpenAsync();
        Assert.AreEqual("旧", reopened.Find("language", "japanese")?.TranslatedName);
        retry = true;
        var updated = await store.UpdateAsync();
        Assert.AreEqual("新", updated.Find("language", "japanese")?.TranslatedName);
    }

    [TestMethod]
    public async Task OpeningADamagedCacheRepairsIt()
    {
        await File.WriteAllTextAsync(Path.Combine(_cache.FullName, "db.text.json.gz"), "broken");
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            Assert.AreEqual("db.text.json.gz", request.RequestUri!.Segments[^1]);
            return Task.FromResult(Release(FirstRevision, "日语"));
        }));
        var store = new TagDatabaseStore(http, _cache.FullName);
        Assert.AreEqual("日语", (await store.OpenAsync()).Find("language", "japanese")?.TranslatedName);
    }

    [TestMethod]
    public async Task ConcurrentFirstOpensShareOneDownloadAndWaitersCanCancel()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var downloads = 0;
        using var http = new HttpClient(new StubHandler(async (request, token) =>
        {
            Assert.AreEqual("db.text.json.gz", request.RequestUri!.Segments[^1]);
            _ = Interlocked.Increment(ref downloads);
            started.SetResult();
            await resume.Task.WaitAsync(token);
            return Release(FirstRevision, "日语");
        }));
        var store = new TagDatabaseStore(http, _cache.FullName);
        var first = store.OpenAsync();
        await started.Task;
        var second = store.OpenAsync();
        using var cancellation = new CancellationTokenSource();
        var canceled = store.OpenAsync(cancellation.Token);
        await cancellation.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => canceled);
        resume.SetResult();
        Assert.AreSame(await first, await second);
        Assert.AreEqual(1, downloads);
    }

    [TestMethod]
    public async Task CanceledUpdateKeepsTheSnapshotAvailableToReaders()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var downloads = 0;
        using var http = new HttpClient(new StubHandler(async (request, token) =>
        {
            if (request.RequestUri!.Segments[^1] is "sha")
                return Revision(SecondRevision);
            if (++downloads is 1)
                return Release(FirstRevision, "日语");
            if (request.RequestUri.Host is "raw.githubusercontent.com")
                throw new HttpRequestException(HttpRequestError.SecureConnectionError);

            Assert.AreEqual("api.github.com", request.RequestUri.Host);
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            throw new AssertFailedException("Expected the download to be canceled.");
        }));
        var store = new TagDatabaseStore(http, _cache.FullName);
        var previous = await store.OpenAsync();
        using var cancellation = new CancellationTokenSource();
        var update = store.UpdateAsync(cancellation.Token);
        await started.Task;
        Assert.AreSame(previous, await store.OpenAsync());
        await cancellation.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => update);
        using var offline = OfflineClient();
        var reopened = await new TagDatabaseStore(offline, _cache.FullName).OpenAsync();
        Assert.AreEqual("日语", reopened.Find("language", "japanese")?.TranslatedName);
    }

    private static HttpClient OfflineClient() =>
        new(new StubHandler((_, _) => throw new AssertFailedException("The disk cache should open offline.")));

    private static HttpResponseMessage Revision(string value) =>
        new(HttpStatusCode.OK) { Content = new StringContent(value) };

    private static HttpResponseMessage Release(string revision, string translation)
    {
        var json = $$"""
            {
                "head": { "sha": "{{revision}}" },
                "version": 7,
                "data": [
                    {
                        "namespace": "language",
                        "data": {
                            "japanese": { "name": "{{translation}}" }
                        }
                    }
                ]
            }
            """;
        using var bytes = new MemoryStream();
        using (var gzip = new GZipStream(bytes, CompressionMode.Compress, true))
        {
            gzip.Write(Encoding.UTF8.GetBytes(json));
        }
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(bytes.ToArray())
        };
    }
}
