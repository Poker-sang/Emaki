using System.Collections.Generic;

namespace Emaki;

/// <summary>
/// Traffic statistics and the uploader's rankings, when the site makes them available.
/// </summary>
public sealed class GalleryStats
{
    public required long TotalVisits { get; init; }

    public required IReadOnlyList<GalleryTraffic> Daily { get; init; }

    public required IReadOnlyList<GalleryTraffic> Monthly { get; init; }

    public required IReadOnlyList<GalleryTraffic> Yearly { get; init; }

    public GalleryRanking? AllTimeRanking { get; init; }

    public GalleryRanking? YearRanking { get; init; }

    public GalleryRanking? MonthRanking { get; init; }

    public GalleryRanking? DayRanking { get; init; }
}

/// <summary>
/// Visits and hits for the period named by the site. Abbreviated chart values are approximate.
/// </summary>
public sealed record GalleryTraffic(string Period, decimal Visits, decimal Hits);

/// <summary>
/// The rank and score reported for one uploader ranking period.
/// </summary>
public sealed record GalleryRanking(long? Rank, long? Score);
