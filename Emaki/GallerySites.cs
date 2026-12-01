using System;

namespace Emaki;

internal static class GallerySites
{
    private static readonly Uri _EHentai = new("https://e-hentai.org/");
    private static readonly Uri _ExHentai = new("https://exhentai.org/");
    private static readonly Uri _PublicApi = new("https://api.e-hentai.org/api.php");
    private static readonly Uri _ExApi = new(_ExHentai, "api.php");

    internal static Uri BaseUri(GallerySite site) => site switch
    {
        GallerySite.EHentai => _EHentai,
        GallerySite.ExHentai => _ExHentai,
        _ => throw new ArgumentOutOfRangeException(nameof(site))
    };

    internal static Uri ApiUri(GallerySite site) => site switch
    {
        GallerySite.EHentai => _PublicApi,
        GallerySite.ExHentai => _ExApi,
        _ => throw new ArgumentOutOfRangeException(nameof(site))
    };

    internal static bool TryGetSite(Uri uri, out GallerySite site)
    {
        site = GallerySite.EHentai;
        if (!uri.IsAbsoluteUri || uri.Scheme is not ("http" or "https") || !uri.IsDefaultPort || uri.UserInfo.Length > 0)
            return false;
        if (uri.IdnHost == _ExHentai.IdnHost)
            site = GallerySite.ExHentai;
        return uri.IdnHost == BaseUri(site).IdnHost;
    }
}
