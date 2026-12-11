using System;
using Misaki;

namespace Emaki;

/// <summary>
/// Settings supplied by the application that owns the client.
/// </summary>
public sealed record EmakiConfiguration
{
    /// <summary>
    /// Selects the site for search, favorites and operations without a gallery URL.
    /// Changes apply to the next operation.
    /// </summary>
    public GallerySite Site
    {
        get;
        set
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value));
            field = value;
        }
    } = GallerySite.EHentai;

    /// <summary>
    /// Tries the public site first when opening a gallery from an ExHentai link.
    /// Changes apply the next time gallery details or an indexed page are requested.
    /// </summary>
    public bool PreferEHentai { get; set; } = true;

    /// <summary>
    /// Uses the separate original download link for <see cref="ArtworkPage.Original" />
    /// when the reader offers one. The default leaves the original source unset.
    /// Changes apply the next time a page is resolved.
    /// </summary>
    public bool UseOriginalImages { get; set; }
}
