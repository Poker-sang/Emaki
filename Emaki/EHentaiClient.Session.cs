using System;
using System.Buffers;
using System.Collections.Generic;
using System.Net;

namespace Emaki;

public sealed partial class EHentaiClient
{
    private static readonly SearchValues<char> _CookieNameCharacters =
        SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789!#$%&'*+-.^_`|~");

    /// <summary>
    /// Parses the non-empty fields of a single browser Cookie request header.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ParseSessionCookies(string header)
    {
        ArgumentNullException.ThrowIfNull(header);
        if (header.AsSpan().ContainsAny('\r', '\n'))
            throw new FormatException("Expected a single Cookie request header.");
        var text = header.Trim();
        if (text.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase))
            text = text[7..];
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var equals = field.IndexOf('=');
            if (equals <= 0)
                throw new FormatException("Expected Cookie name/value pairs.");
            var name = field[..equals].Trim();
            if (name.Length is 0 || name[0] is '$' || name.AsSpan().ContainsAnyExcept(_CookieNameCharacters))
                throw new FormatException("Invalid gallery Cookie name.");
            var value = field[(equals + 1)..].Trim();
            var content = value.AsSpan();
            if (content is ['"', .., '"'])
                content = content[1..^1];
            if (content.IsEmpty)
                continue;
            if (content.ContainsAnyExceptInRange('!', '~') || content.ContainsAny("\";,\\"))
                throw new FormatException("Invalid gallery Cookie value.");
            result[name] = value;
        }
        if (result.Count is 0)
            throw new FormatException("Expected a non-empty Cookie field.");
        return result;
    }

    /// <summary>
    /// Replaces the gallery session with a browser Cookie request header.
    /// Pass <see langword="null"/> or an empty string to sign out.
    /// </summary>
    /// <remarks>
    /// Requires a client constructed with a cookie container.
    /// The member credentials are shared with the gallery sites and API.
    /// ExHentai's igneous cookie is scoped to ExHentai.
    /// Other cookies are scoped to the exact host of <paramref name="sourceSite"/>,
    /// or the currently configured site if the caller omits it.
    /// </remarks>
    public void SetSessionCookies(string? header, GallerySite? sourceSite = null)
    {
        var cookies = _cookies ?? throw new InvalidOperationException("The HTTP clients manage their own cookies.");
        var session = new CookieContainer(cookies.Capacity, cookies.PerDomainCapacity, cookies.MaxCookieSize);
        if (!string.IsNullOrEmpty(header))
        {
            try
            {
                var origin = GallerySites.BaseUri(sourceSite ?? Site);
                foreach (var (name, value) in ParseSessionCookies(header))
                {
                    switch (name)
                    {
                        case "ipb_member_id":
                        case "ipb_pass_hash":
                            AddCookie(".e-hentai.org");
                            AddCookie(".exhentai.org");
                            break;
                        case "igneous":
                            AddCookie(".exhentai.org");
                            break;
                        default:
                            session.Add(origin, new Cookie(name, value, "/") { Secure = true });
                            break;
                    }

                    void AddCookie(string domain) => session.Add(new Cookie(name, value, "/", domain) { Secure = true });
                }
            }
            catch (CookieException)
            {
                // CookieException can contain the supplied value.
                throw new FormatException("Invalid gallery Cookie header.");
            }
        }

        lock (cookies)
        {
            foreach (Cookie cookie in cookies.GetAllCookies())
            {
                var domain = cookie.Domain.TrimStart('.');
                if (domain.Equals("e-hentai.org", StringComparison.OrdinalIgnoreCase)
                    || domain.EndsWith(".e-hentai.org", StringComparison.OrdinalIgnoreCase)
                    || domain.Equals("exhentai.org", StringComparison.OrdinalIgnoreCase)
                    || domain.EndsWith(".exhentai.org", StringComparison.OrdinalIgnoreCase))
                    cookie.Expired = true;
            }
            foreach (Cookie cookie in session.GetAllCookies())
                cookies.Add(cookie);
        }
    }
}
