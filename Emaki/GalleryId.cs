using System;
using System.Globalization;

namespace Emaki;

/// <summary>
/// The gallery number and access token from a public E-Hentai gallery link.
/// </summary>
public readonly record struct GalleryId
{
    public GalleryId(long gid, string token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(gid);
        if (!IsValidToken(token))
            throw new ArgumentException("Expected a ten-digit hexadecimal gallery token.", nameof(token));
        Gid = gid;
        Token = token.ToLowerInvariant();
    }

    public long Gid { get; }
    public string Token { get; }

    public Uri WebsiteUri => new(EHentaiClient.GalleryBaseUri, $"g/{this}/");

    public override string ToString() => FormattableString.Invariant($"{Gid}/{Token}");

    public static GalleryId Parse(string value) => TryParse(value, out var id)
        ? id
        : throw new FormatException("Expected a public E-Hentai gallery URL or gid/token.");

    public static bool TryParse(string? value, out GalleryId id)
    {
        id = default;
        if (string.IsNullOrWhiteSpace(value))
            return false;
        var path = value.Trim();
        if (Uri.TryCreate(path, UriKind.Absolute, out var uri))
        {
            if (!IsGalleryHost(uri) || !uri.AbsolutePath.StartsWith("/g/", StringComparison.Ordinal))
                return false;
            path = uri.AbsolutePath[3..];
        }

        var parts = path.TrimEnd('/').Split('/');
        if (parts is not [var number, var token] || !IsValidToken(token)
            || !long.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var gid) || gid <= 0)
            return false;

        id = new GalleryId(gid, token);
        return true;
    }

    internal static bool IsGalleryHost(Uri uri) => uri.IsAbsoluteUri && uri.Scheme is "http" or "https"
        && uri.IdnHost == "e-hentai.org" && uri.IsDefaultPort && uri.UserInfo.Length is 0;

    internal static bool IsValidToken(string? token) =>
        token is { Length: 10 } && token.AsSpan().IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;
}
