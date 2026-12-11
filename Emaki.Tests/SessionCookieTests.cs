using System;
using System.Net;
using System.Net.Http;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Emaki.Tests;

[TestClass]
public sealed class SessionCookieTests
{
    [TestMethod]
    public void ReplacingAndClearingTheSessionUpdatesOnlyTheGalleryDomains()
    {
        var cookies = new CookieContainer();
        using var client = new EHentaiClient(cookies);
        var gallery = new Uri("https://e-hentai.org/");
        var api = new Uri("https://api.e-hentai.org/api.php");
        var ex = new Uri("https://exhentai.org/");
        var unrelated = new Uri("https://example.org/");
        cookies.Add(unrelated, new Cookie("other", "keep"));

        client.SetSessionCookies("Cookie: ipb_member_id=1; ipb_pass_hash=fixture=one; igneous=example; uconfig=test;");
        Assert.AreEqual("fixture=one", cookies.GetCookies(api)["ipb_pass_hash"]?.Value);
        Assert.AreEqual("1", cookies.GetCookies(ex)["ipb_member_id"]?.Value);
        Assert.IsNull(cookies.GetCookies(gallery)["igneous"]);
        Assert.AreEqual("example", cookies.GetCookies(ex)["igneous"]?.Value);
        Assert.IsNull(cookies.GetCookies(ex)["uconfig"]);
        Assert.IsNull(cookies.GetCookies(api)["uconfig"]);
        Assert.IsNull(cookies.GetCookies(unrelated)["ipb_pass_hash"]);
        Assert.IsEmpty(cookies.GetCookieHeader(new Uri("http://e-hentai.org/")));

        client.SetSessionCookies("ipb_member_id=2; ipb_pass_hash=fixture-two");
        Assert.AreEqual("2", cookies.GetCookies(ex)["ipb_member_id"]?.Value);
        Assert.IsNull(cookies.GetCookies(ex)["igneous"]);
        Assert.IsNull(cookies.GetCookies(gallery)["uconfig"]);
        client.SetSessionCookies(null);
        Assert.IsEmpty(cookies.GetCookieHeader(gallery));
        Assert.IsEmpty(cookies.GetCookieHeader(api));
        Assert.IsEmpty(cookies.GetCookieHeader(ex));
        Assert.AreEqual("keep", cookies.GetCookies(unrelated)["other"]?.Value);
    }

    [TestMethod]
    [DataRow("ipb_member_id=2; fixture-sensitive")]
    [DataRow("ipb_member_id=2; ipb_pass_hash=fixture-sensitive\r\nOther: value")]
    [DataRow("Cookie: ; ;")]
    [DataRow(" \t ")]
    [DataRow("empty= ; another=")]
    [DataRow("invalid name=fixture-sensitive")]
    [DataRow("other=fixture-sensitive,second")]
    [DataRow("ipb_member_id=2; ipb_pass_hash=fixture-sensitive; $invalid=value")]
    public void InvalidInputLeavesThePreviousSessionIntactAndRedactsTheError(string input)
    {
        var cookies = new CookieContainer();
        using var client = new EHentaiClient(cookies);
        client.SetSessionCookies("ipb_member_id=1; ipb_pass_hash=fixture-one");
        var error = Assert.ThrowsExactly<FormatException>(() => client.SetSessionCookies(input));
        Assert.DoesNotContain("fixture-sensitive", error.ToString());
        Assert.AreEqual("1", cookies.GetCookies(new Uri("https://e-hentai.org/"))["ipb_member_id"]?.Value);
    }

    [TestMethod]
    [DataRow("ipb_member_id=2", "ipb_member_id", "2")]
    [DataRow("Cookie: ipb_pass_hash=only=one", "ipb_pass_hash", "only=one")]
    [DataRow("igneous=value", "igneous", "value")]
    [DataRow("uconfig=disabled; unused=", "uconfig", "disabled")]
    public void SingleCookiesCanBeParsedAndInstalledWithoutOtherFields(string header, string name, string value)
    {
        var fields = EHentaiClient.ParseSessionCookies(header);
        Assert.HasCount(1, fields);
        Assert.AreEqual(value, fields[name]);
        var cookies = new CookieContainer();
        using var client = new EHentaiClient(cookies);
        client.SetSessionCookies(header, GallerySite.ExHentai);
        var ex = new Uri("https://exhentai.org/");
        Assert.AreEqual(value, cookies.GetCookies(ex)[name]?.Value);
        client.SetSessionCookies("");
        Assert.IsEmpty(cookies.GetCookieHeader(ex));
    }

    [TestMethod]
    public void CallerOwnedClientsKeepControlOfTheirSession()
    {
        using var http = new HttpClient();
        using var client = new EHentaiClient(http, http);
        Assert.ThrowsExactly<InvalidOperationException>(() => client.SetSessionCookies(null));
    }
}
