using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Emaki.Net;
using Emaki.Net.Requests;
using HtmlAgilityPack;

namespace Emaki;

public sealed partial class EHentaiClient
{
    /// <summary>
    /// Reads the gallery's traffic charts and any rankings available to the current session.
    /// </summary>
    public async Task<GalleryStats> GetGalleryStatsAsync(GalleryId id, CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(id.Gid);
        var uri = RequestEncoding.Query(
            new Uri(GalleryBaseUri, "stats.php"),
            new GalleryQuery(id.Gid, id.Token),
            EmakiJsonSerializerContext.Default.GalleryQuery);
        var document = await GetDocumentAsync(uri, token).ConfigureAwait(false);
        var box = document.DocumentNode.Descendants().FirstOrDefault(node => node.HasClass("stuffbox")
            && node.SelectSingleNode("p/strong") is not null);
        var total = ReadStatInteger(box?.SelectSingleNode("p/strong"))
            ?? throw new InvalidDataException("The gallery statistics page contains no visit count.");
        var graphs = document.GetElementbyId("graphs")?.Elements("div").ToArray() ?? [];
        if (graphs.Length < 3)
            throw new InvalidDataException("The gallery statistics page contains incomplete traffic charts.");
        var rankings = box?.SelectNodes("table/tr | table/tbody/tr");
        return new GalleryStats
        {
            TotalVisits = total,
            Daily = ReadGalleryTraffic(graphs[0]),
            Monthly = ReadGalleryTraffic(graphs[1]),
            Yearly = ReadGalleryTraffic(graphs[2]),
            AllTimeRanking = ReadGalleryRanking(rankings?.ElementAtOrDefault(1)),
            YearRanking = ReadGalleryRanking(rankings?.ElementAtOrDefault(3)),
            MonthRanking = ReadGalleryRanking(rankings?.ElementAtOrDefault(5)),
            DayRanking = ReadGalleryRanking(rankings?.ElementAtOrDefault(7))
        };
    }

    private static IReadOnlyList<GalleryTraffic> ReadGalleryTraffic(HtmlNode graph)
    {
        var table = graph.Descendants("table").FirstOrDefault();
        var rows = table?.SelectNodes("tr | tbody/tr");
        if (rows is not { Count: >= 8 })
            throw new InvalidDataException("The gallery traffic chart is missing its data rows.");
        var periods = rows[3].Elements("td").Where(cell => cell.HasClass("stdk")).ToArray();
        var visits = rows[5].Elements("td").Where(cell => cell.HasClass("stdv")).ToArray();
        var hits = rows[7].Elements("td").Where(cell => cell.HasClass("stdv")).ToArray();
        if (periods.Length is 0 || periods.Length != visits.Length || periods.Length != hits.Length)
            throw new InvalidDataException("The gallery traffic chart has incomplete columns.");
        var traffic = new GalleryTraffic[periods.Length];
        for (var i = 0; i < periods.Length; ++i)
        {
            if (SiteText(periods[i]) is not { } period
                || ParseSiteAmount(SiteText(visits[i]) ?? "") is not { } visitCount
                || ParseSiteAmount(SiteText(hits[i]) ?? "") is not { } hitCount)
                throw new InvalidDataException("The gallery traffic chart contains an invalid entry.");
            traffic[i] = new GalleryTraffic(period, visitCount, hitCount);
        }
        return traffic;
    }

    private static GalleryRanking? ReadGalleryRanking(HtmlNode? row)
    {
        var cells = row?.Elements("td").ToArray();
        if (cells is not { Length: >= 5 })
            return null;
        var rank = ReadStatInteger(cells[3]);
        var score = ReadStatInteger(cells[4]);
        return rank is null && score is null ? null : new GalleryRanking(rank, score);
    }

    private static long? ReadStatInteger(HtmlNode? node) =>
        long.TryParse(SiteText(node), NumberStyles.Integer | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
}
