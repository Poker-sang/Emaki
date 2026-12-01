using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Misaki;

namespace Emaki.Tests;

[TestClass]
public sealed class GalleryModelTests
{
    private const string Metadata = """
        {
          "gid":42, "token":"0123456789", "title":"Gallery", "title_jpn":"画集", "category":"Non-H",
          "thumb":"https://example.org/cover.jpg", "uploader":"(Disowned)", "posted":"1700000000",
          "filecount":"1", "filesize":4500000000, "rating":"4.75", "expunged":false,
          "torrentcount":"1", "torrents":[{"hash":"abcd","added":"1700000001","name":"gallery.zip","tsize":"320","fsize":"4500000000"}],
          "tags":["artist:one & two","language:english","other:ai generated","untagged"]
        }
        """;

    [TestMethod]
    public void VersionReferencesSurviveGalleryHistorySerialization()
    {
        const string metadata = """
            {
                "gid":42, "token":"0123456789", "title":"Gallery", "filecount":1,
                "parent_gid":"40", "parent_key":"0000000040",
                "first_gid":20, "first_key":"0000000020",
                "current_gid":"45", "current_key":"0000000045"
            }
            """;
        var gallery = Gallery.Deserialize(Gallery.Deserialize(metadata).Serialize());

        Assert.AreEqual(new GalleryId(40, "0000000040"), gallery.ParentVersion);
        Assert.AreEqual(new GalleryId(20, "0000000020"), gallery.FirstVersion);
        Assert.AreEqual(new Uri("https://e-hentai.org/g/45/0000000045/"), gallery.CurrentVersion?.WebsiteUri);
        Assert.IsNull(Gallery.Deserialize(Metadata).ParentVersion);
    }

    [TestMethod]
    public void MapsGdataToMisakiAndPreservesTorrentMetadata()
    {
        var gallery = Gallery.Deserialize(Metadata);
        IArtworkInfo artwork = gallery;
        Assert.AreEqual("ehentai", artwork.Platform);
        Assert.AreEqual("42/0123456789", artwork.Id);
        Assert.AreEqual(new Uri("https://e-hentai.org/g/42/0123456789/"), artwork.WebsiteUri);
        Assert.AreEqual(ImageType.ImageSet, artwork.ImageType);
        Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1700000000), artwork.CreateDate);
        Assert.AreEqual("english", artwork.Tags[new TagCategory("language")].Single().Name);
        Assert.AreEqual("untagged", artwork.Tags[ITagCategory.Empty].Single().Name);
        Assert.AreEqual("one & two", artwork.Authors.Single().Name);
        Assert.AreEqual(new Uri("https://e-hentai.org/tag/artist:one%20%26%20two"), artwork.Authors.Single().WebsiteUri);
        Assert.IsEmpty(artwork.Uploaders);
        Assert.IsTrue(artwork.IsAiGenerated);
        Assert.AreEqual(4.75, gallery.Rating);
        Assert.AreEqual(1, gallery.TorrentCount);
        Assert.AreEqual(4500000000UL, gallery.FileSize);
        var torrent = gallery.Torrents.Single();
        Assert.AreEqual("gallery.zip", torrent.Name);
        Assert.AreEqual(320UL, torrent.TorrentFileSize);
        Assert.AreEqual(4500000000UL, torrent.FileSize);
        Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1700000001), torrent.AddedDate);
    }

    [TestMethod]
    public async Task RetriesCancelledPageAndRestoresStableGalleryMetadataFromHistory()
    {
        var gallery = Gallery.Deserialize(Metadata);
        using var cancel = new CancellationTokenSource();
        var requests = 0;
        using var http = new HttpClient(new StubHandler(async (request, token) =>
        {
            if (++requests is 1)
            {
                await cancel.CancelAsync();
                token.ThrowIfCancellationRequested();
            }
            var html = request.RequestUri!.AbsolutePath.StartsWith("/g/", StringComparison.Ordinal)
                ? """<div id="gdt"><a href="/s/aaaaaaaaaa/42-1"></a></div>"""
                : """<img id="img" src="https://example.org/session-image.jpg" width="120" height="240">""";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(html)
            };
        }));
        using var client = new EHentaiClient(http, http);

        await Assert.ThrowsAsync<OperationCanceledException>(() => client.GetPageAsync(gallery, 0, cancel.Token).AsTask());
        var page = await client.GetPageAsync(gallery, 0);
        var display = Assert.IsInstanceOfType<FileSource>(page.Display);
        Assert.AreEqual(new Uri("https://example.org/session-image.jpg"), display.Uri);
        Assert.AreEqual(3, requests);

        var serialized = gallery.Serialize();
        Assert.AreEqual("Emaki.Gallery", gallery.SerializeKey);
        Assert.DoesNotContain("session-image.jpg", serialized);
        var restored = Gallery.Deserialize(serialized);
        Assert.AreEqual(gallery.PageCount, restored.PageCount);
        var restoredPage = await client.GetPageAsync(restored, 0);
        var restoredDisplay = Assert.IsInstanceOfType<FileSource>(restoredPage.Display);
        Assert.AreEqual(display.Uri, restoredDisplay.Uri);
        Assert.AreEqual(gallery.Title, restored.Title);
        Assert.AreEqual(gallery.Id, restored.Id);
        Assert.AreEqual(gallery.JapaneseTitle, restored.JapaneseTitle);
        Assert.AreEqual(gallery.Torrents.Single().FileSize, restored.Torrents.Single().FileSize);
        Assert.AreEqual(gallery.Thumbnails.Single().Uri, restored.Thumbnails.Single().Uri);
    }
}
