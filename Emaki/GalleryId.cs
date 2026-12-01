using System;
using System.Globalization;

namespace Emaki;

/// <summary>
/// The site, gallery number and access token from an E-Hentai or ExHentai gallery link.
/// </summary>
public readonly record struct GalleryId
{
    public GalleryId(long gid, string token) : this(gid, token, GallerySite.EHentai)
    {
    }

    public GalleryId(long gid, string token, GallerySite site)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(gid);
        if (!IsValidToken(token))
            throw new ArgumentException("Expected a ten-digit hexadecimal gallery token.", nameof(token));
        _ = GallerySites.BaseUri(site);
        Gid = gid;
        Token = token.ToLowerInvariant();
        Site = site;
    }

    public long Gid { get; }
    public string Token { get; }

    public GallerySite Site { get; }

    public Uri WebsiteUri => new(GallerySites.BaseUri(Site), $"g/{this}/");

    public override string ToString() => FormattableString.Invariant($"{Gid}/{Token}");

    public static GalleryId Parse(string value) => Parse(value, GallerySite.EHentai);

    public static GalleryId Parse(string value, GallerySite defaultSite) => TryParse(value, out var id, defaultSite)
        ? id
        : throw new FormatException("Expected an E-Hentai or ExHentai gallery URL or gid/token.");

    public static bool TryParse(string? value, out GalleryId id) => TryParse(value, out id, GallerySite.EHentai);

    public static bool TryParse(string? value, out GalleryId id, GallerySite defaultSite)
    {
        id = default;
        if (string.IsNullOrWhiteSpace(value))
            return false;
        var path = value.Trim();
        var site = defaultSite;
        if (Uri.TryCreate(path, UriKind.Absolute, out var uri))
        {
            if (!GallerySites.TryGetSite(uri, out site) || !uri.AbsolutePath.StartsWith("/g/", StringComparison.Ordinal))
                return false;
            path = uri.AbsolutePath[3..];
        }

        var parts = path.TrimEnd('/').Split('/');
        if (parts is not [var number, var token] || !IsValidToken(token)
            || !long.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var gid) || gid <= 0)
            return false;

        id = new GalleryId(gid, token, site);
        return true;
    }

    internal static bool IsGalleryHost(Uri uri) => GallerySites.TryGetSite(uri, out _);

    internal static bool IsValidToken(string? token) =>
        token is { Length: 10 } && token.AsSpan().IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;
}
