using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Emaki.Tests;

[TestClass]
public sealed class GalleryStatsTests
{
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ReadsChartsAndOptionalUploaderRankings(bool owner)
    {
        const string rankings = """
            <table><tbody>
              <tr><th>All time</th></tr>
              <tr><td></td><td></td><td></td><td>12</td><td>3,450</td></tr>
              <tr><th>Year</th></tr>
              <tr><td></td><td></td><td></td><td>21</td><td>250</td></tr>
              <tr><th>Month</th></tr>
              <tr><td></td><td></td><td></td><td>19</td><td>45</td></tr>
              <tr><th>Day</th></tr>
              <tr><td></td><td></td><td></td><td>-</td><td>0</td></tr>
            </tbody></table>
            """;
        var html = $"""
            <div class="stuffbox">
              <p>Total visits: <strong>4,200,008</strong></p>
              {(owner ? rankings : "")}
              <div id="graphs">
                {Graph("1st", "2nd")}
                {Graph("April", "May")}
                {Graph("2024", "2025")}
              </div>
            </div>
            """;
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            Assert.AreEqual(HttpMethod.Get, request.Method);
            Assert.AreEqual(new Uri("https://e-hentai.org/stats.php?gid=42&t=0123456789"), request.RequestUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(html)
            });
        }));
        using var client = new EHentaiClient(http, http);

        var stats = await client.GetGalleryStatsAsync(new GalleryId(42, "0123456789"));

        Assert.AreEqual(4200008L, stats.TotalVisits);
        Assert.AreEqual(new GalleryTraffic("1st", 0, 0), stats.Daily[0]);
        Assert.AreEqual(new GalleryTraffic("May", 16200000, 570000), stats.Monthly[1]);
        Assert.AreEqual("2025", stats.Yearly[1].Period);
        Assert.AreEqual(owner ? new GalleryRanking(12, 3450) : null, stats.AllTimeRanking);
        Assert.AreEqual(owner ? new GalleryRanking(21, 250) : null, stats.YearRanking);
        Assert.AreEqual(owner ? new GalleryRanking(19, 45) : null, stats.MonthRanking);
        Assert.AreEqual(owner ? new GalleryRanking(null, 0) : null, stats.DayRanking);
    }

    [TestMethod]
    public async Task IncompleteTrafficChartsAreReported()
    {
        using var http = new HttpClient(new StubHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""<div class="stuffbox"><p><strong>1</strong></p></div>""")
            })));
        using var client = new EHentaiClient(http, http);

        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            client.GetGalleryStatsAsync(new GalleryId(42, "0123456789")));
    }

    private static string Graph(string first, string second) =>
        $"""
        <div><table>
          <tr></tr><tr></tr><tr></tr>
          <tr><td></td><td class="stdk">{first}</td><td class="stdk">{second}</td></tr>
          <tr></tr>
          <tr><td>Visits</td><td class="stdv">0</td><td class="stdv">16.2M</td></tr>
          <tr></tr>
          <tr><td>Hits</td><td class="stdv">0</td><td class="stdv">570K</td></tr>
        </table></div>
        """;
}
