using Misaki;

namespace Emaki;

/// <summary>
/// Settings supplied by the application that owns the client.
/// </summary>
public sealed record EmakiConfiguration
{
    /// <summary>
    /// Selects the site for search, favorites and operations without a gallery URL.
    /// </summary>
    public GallerySite Site { get; init; } = GallerySite.EHentai;

    /// <summary>
    /// Tries the public site first when opening a gallery from an ExHentai link.
    /// </summary>
    public bool PreferEHentai { get; init; } = true;

    /// <summary>
    /// Uses the separate original download link for <see cref="ArtworkPage.Original" />
    /// when the reader offers one. The default leaves the original source unset.
    /// Changes apply the next time a page is resolved.
    /// </summary>
    public bool UseOriginalImages { get; set; }
}
