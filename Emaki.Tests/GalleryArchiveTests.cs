using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using System.Web;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Emaki.Tests;

[TestClass]
public sealed class GalleryArchiveTests
{
    private static readonly Uri _archiver = new("https://e-hentai.org/archiver.php?gid=42&token=0123456789&or=1");
    private const string Offers = """
        <div id="db"><p>You have 1,200 GP and 3,400 Credits</p><div>
        <div><p>Size: <strong>15 MB</strong></p><div>Cost: <strong>100 GP</strong></div>
        <form><input type="hidden" name="dltype" value="org"><div><input type="submit" name="dlcheck" value="Download Original Archive"></div></form></div>
        <div><p>Size: <strong>8 MB</strong></p><div>Cost: <strong>Free!</strong></div>
        <form><input type="hidden" name="dltype" value="res"><div><input type="submit" name="dlcheck" value="Download Resample Archive"></div></form></div></div>
        <table><tr><td><p><a onclick="return hathdl('1280')">1280x</a></p><p>Size</p><p>6 MB</p><p>Cost</p><p>20 GP</p></td></tr></table></div>
        """;

    [TestMethod]
    public async Task ArchiveReadsOffersAndResolvesTheReadyDownloadUsingTheMediaClient()
    {
        var posts = 0;
        using var api = new HttpClient(new StubHandler(async (request, token) =>
        {
            Assert.AreEqual(_archiver, request.RequestUri);
            if (request.Method == HttpMethod.Get)
                return Reply(Offers);
            var form = HttpUtility.ParseQueryString(await request.Content!.ReadAsStringAsync(token));
            Assert.AreEqual("res", form["dltype"]);
            Assert.AreEqual("Download Resample Archive", form["dlcheck"]);
            posts++;
            return Reply(posts == 1 ? "<div id='continue'>Preparing...</div>"
                : "<div id='continue'><a href='https://node.hath.network:1234/archive/ticket'>Continue</a></div>");
        }));
        using var media = new HttpClient(new StubHandler((request, _) =>
        {
            Assert.AreEqual("node.hath.network", request.RequestUri!.Host);
            return Task.FromResult(Reply("<div id='db'><p><a href='file?key=abc&amp;autostart=1'>Download</a></p></div>"));
        }));
        using var client = new EHentaiClient(api, media);
        var offers = await client.GetArchiveAsync(_archiver);
        Assert.AreEqual(GalleryArchiveStatus.Offers, offers.Status);
        Assert.AreEqual(1200L, offers.GalleryPoints);
        Assert.AreEqual(3400L, offers.Credits);
        Assert.AreEqual(new GalleryArchiveOption(GalleryArchiveFormat.Original, "15 MB", "100 GP", "Download Original Archive", true), offers.Options[0]);
        Assert.AreEqual("Free!", offers.Options[1].Cost);
        Assert.AreEqual(new HathArchiveOption("1280x", "1280", "6 MB", "20 GP"), offers.HathOptions.Single());
        var first = await client.UnlockArchiveAsync(_archiver, GalleryArchiveFormat.Resampled);
        Assert.AreEqual(GalleryArchiveStatus.Preparing, first.Status);
        Assert.IsNull(first.ContinueUri);
        var ready = await client.UnlockArchiveAsync(_archiver, GalleryArchiveFormat.Resampled);
        Assert.AreEqual(GalleryArchiveStatus.Ready, ready.Status);
        var download = await client.GetArchiveDownloadUriAsync(ready.ContinueUri!);
        Assert.AreEqual("https://node.hath.network:1234/archive/file?key=abc&start=1", download.AbsoluteUri);
    }

    [TestMethod]
    public async Task HathRequestPreservesResolutionAndCancellationChecksCurrentState()
    {
        var posts = 0;
        var reads = 0;
        using var http = new HttpClient(new StubHandler(async (request, token) =>
        {
            if (request.Method == HttpMethod.Get)
            {
                reads++;
                return Reply(Offers);
            }
            var form = HttpUtility.ParseQueryString(await request.Content!.ReadAsStringAsync(token));
            posts++;
            if (posts == 1)
            {
                Assert.AreEqual("org", form["hathdl_xres"]);
                return Reply("<div id='db'><p>Your archive has been queued.</p></div>");
            }
            Assert.AreEqual("1", form["invalidate_sessions"]);
            return Reply("");
        }));
        using var client = new EHentaiClient(http, http);
        Assert.AreEqual("Your archive has been queued.", await client.RequestHathDownloadAsync(_archiver, "org"));
        Assert.AreEqual(GalleryArchiveStatus.Offers, (await client.CancelArchiveAsync(_archiver)).Status);
        Assert.AreEqual(2, posts);
        Assert.AreEqual(1, reads);
    }

    [TestMethod]
    public async Task InvalidArchiveLinksAndInsufficientFundsCannotBecomeReadyDownloads()
    {
        var calls = 0;
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            calls++;
            return Task.FromResult(Reply(request.Method == HttpMethod.Get ? "<div id='continue'><a href='https://example.com/archive'>Continue</a></div>"
                : "You do not have enough funds to download this archive. Obtain some Credits or GP and try again."));
        }));
        using var client = new EHentaiClient(http, http);
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.CancelArchiveAsync(new Uri("https://e-hentai.org.example/archiver.php")));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.GetArchiveDownloadUriAsync(new Uri("https://e-hentai.org@evil.example/")));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => client.GetArchiveAsync(_archiver));
        var error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => client.UnlockArchiveAsync(_archiver, GalleryArchiveFormat.Original));
        Assert.Contains("not have enough funds", error.Message);
        Assert.AreEqual(2, calls);
    }

    [TestMethod]
    [DataRow(GallerySite.EHentai, "e-hentai.org")]
    [DataRow(GallerySite.ExHentai, "exhentai.org")]
    public async Task TorrentListReturnsDownloadLinkAndMagnetForTheSameHash(GallerySite site, string host)
    {
        const string hash = "0123456789abcdef0123456789abcdef01234567";
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            Assert.AreEqual("/gallerytorrents.php?gid=42&t=0123456789", request.RequestUri!.PathAndQuery);
            Assert.AreEqual(host, request.RequestUri.Host);
            return Task.FromResult(Reply($"""
                <div id="torrentinfo"><div><form><div><table>
                <tr><td><span>Posted:</span><span style="color:red">2024-01-03</span></td><td>Size: 64 MB</td><td>Seeds: 15</td><td>Peers: 2</td><td>Downloads: 1,024</td></tr>
                <tr><td>Uploader: Name</td></tr><tr><td><a href="https://ehtracker.org/get/{hash}.torrent?k=12">The archive</a></td></tr>
                </table></div></form><form>This torrent was expunged.</form></div></div>
                """));
        }));
        using var client = new EHentaiClient(http, http);
        var listing = (await client.GetTorrentsAsync(new GalleryId(42, "0123456789", site))).Single();
        Assert.AreEqual("The archive", listing.Name);
        Assert.AreEqual(15, listing.Seeds);
        Assert.AreEqual(2, listing.Peers);
        Assert.AreEqual(1024, listing.Downloads);
        Assert.AreEqual("Name", listing.Uploader);
        Assert.AreEqual("64 MB", listing.Size);
        Assert.IsTrue(listing.Outdated);
        Assert.AreEqual($"magnet:?xt=urn:btih:{hash}", listing.MagnetUri!.OriginalString);
        Assert.AreEqual($"https://ehtracker.org/get/{hash}.torrent?k=12", listing.DownloadUri.AbsoluteUri);
    }

    private static HttpResponseMessage Reply(string html) => new(HttpStatusCode.OK) { Content = new StringContent(html) };

    [TestMethod]
    public async Task ExArchiveKeepsItsOriginAndOpaqueDownloadParameters()
    {
        var archive = new Uri("https://exhentai.org/archiver.php?gid=42&token=0123456789");
        var writes = 0;
        using var api = new HttpClient(new StubHandler((request, _) =>
        {
            Assert.AreEqual("exhentai.org", request.RequestUri!.Host);
            if (request.Method == HttpMethod.Post)
            {
                ++writes;
                Assert.AreEqual(archive, request.RequestUri);
                return Task.FromResult(Reply("<div id='continue'><a href='/ready?ticket=ab%2B'>Continue</a></div>"));
            }
            Assert.AreEqual("/ready?ticket=ab%2B", request.RequestUri.PathAndQuery);
            return Task.FromResult(Reply("<div id='db'><p><a href='file?sig=a%2Bb&amp;k=x%20y&amp;k=z&amp;autostart=1'>Get</a></p></div>"));
        }));
        using var media = new HttpClient(new StubHandler((_, _) => throw new AssertFailedException("Unexpected media request.")));
        using var client = new EHentaiClient(api, media);
        var ready = await client.UnlockArchiveAsync(archive, GalleryArchiveFormat.Original);
        var file = await client.GetArchiveDownloadUriAsync(ready.ContinueUri!);
        Assert.AreEqual("https://exhentai.org/file?sig=a%2Bb&k=x%20y&k=z&start=1", file.AbsoluteUri);
        Assert.AreEqual(1, writes);
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.CancelArchiveAsync(new Uri("https://exhentai.org.evil.example/archiver.php")));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.GetArchiveDownloadUriAsync(new Uri("https://evil.example@exhentai.org/ready")));
    }
}
