using System;
using System.Collections.Generic;

namespace Emaki;

/// <summary>
/// A single site result page. Pass either navigation link to SearchPageAsync to keep the site's cursor and filters.
/// SearchSummary retains the site's wording for approximate result counts.
/// </summary>
public sealed record GallerySearchPage(
    IReadOnlyList<Gallery> Galleries,
    Uri? PreviousPage,
    Uri? NextPage,
    string? SearchSummary,
    FavoriteSortOrder? FavoriteSort);
