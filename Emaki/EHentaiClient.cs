using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;
using Emaki.Net;
using HtmlAgilityPack;
using Misaki;

[assembly: InternalsVisibleTo("Emaki.Tests")]

namespace Emaki;

/// <summary>
/// Reads galleries from E-Hentai and exposes them through the Misaki artwork contracts.
/// </summary>
public sealed partial class EHentaiClient : IGetArtworkService, IDownloadHttpClientService, IDisposable
{
    public const string PlatformKey = IPlatformInfo.EHentai;
    internal static Uri GalleryBaseUri => GallerySites.BaseUri(GallerySite.EHentai);

    private readonly HttpClient _apiClient;
    private readonly HttpClient _imageClient;
    private readonly bool _ownsClients;
    private readonly CookieContainer? _cookies;

    public EHentaiClient() : this(new CookieContainer())
    {
    }

    /// <summary>
    /// Shares a domain-scoped cookie jar between site requests and media downloads.
    /// </summary>
    public EHentaiClient(CookieContainer cookies)
    {
        ArgumentNullException.ThrowIfNull(cookies);
        _cookies = cookies;
        _apiClient = new HttpClient(new HttpClientHandler
        {
            CookieContainer = cookies
        });
        _imageClient = new HttpClient(new HttpClientHandler
        {
            CookieContainer = cookies
        });
        _ownsClients = true;
        _imageClient.DefaultRequestHeaders.Referrer = GalleryBaseUri;
    }

    /// <summary>
    /// Uses caller-owned clients for site/API requests and image downloads respectively.
    /// </summary>
    public EHentaiClient(HttpClient apiClient, HttpClient imageClient)
    {
        _apiClient = apiClient ?? throw new ArgumentNullException(nameof(apiClient));
        _imageClient = imageClient ?? throw new ArgumentNullException(nameof(imageClient));
    }

    public string Platform => PlatformKey;

    /// <summary>
    /// Selects the site for search, favorites and operations without a gallery URL.
    /// </summary>
    public GallerySite Site
    {
        get;
        init
        {
            var origin = GallerySites.BaseUri(value);
            field = value;
            if (_ownsClients)
                _imageClient.DefaultRequestHeaders.Referrer = origin;
        }
    }

    /// <summary>
    /// Tries the public site first when opening details from an ExHentai link.
    /// </summary>
    public bool PreferEHentai { get; init; } = true;

    internal bool CanUseExHentai
    {
        get
        {
            if (Site is GallerySite.ExHentai)
                return true;
            var session = _cookies?.GetCookies(GallerySites.BaseUri(GallerySite.ExHentai));
            return session?["ipb_member_id"]?.Value is { Length: > 0 }
                && session["ipb_pass_hash"]?.Value is { Length: > 0 };
        }
    }

    public HttpClient GetApiClient() => _apiClient;

    public HttpClient GetImageDownloadClient() => _imageClient;

    /// <summary>
    /// Opens a display image or original file with the media client's session.
    /// The caller owns the returned stream.
    /// </summary>
    public async Task<Stream> OpenImageAsync(ReaderImage image, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (image.Site is not { } source || !_ownsClients && _imageClient.DefaultRequestHeaders.Referrer is not null)
            return await _imageClient.GetStreamAsync(image.Uri, token).ConfigureAwait(false);

        using var request = new HttpRequestMessage(HttpMethod.Get, image.Uri);
        request.Headers.Referrer = GallerySites.BaseUri(source);
        var response = await _imageClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        try
        {
            _ = response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    async Task<IArtworkInfo> IGetArtworkService.GetArtworkAsync(string id, CancellationToken token) =>
        await GetGalleryAsync(GalleryId.Parse(id, Site), token).ConfigureAwait(false);

    private async Task<HtmlDocument> GetDocumentAsync(Uri uri, CancellationToken token)
    {
        using var response = await _apiClient.GetAsync(uri, token).ConfigureAwait(false);
        return await ReadSiteDocumentAsync(response, token).ConfigureAwait(false);
    }

    private async Task<HtmlDocument> PostSiteFormAsync<T>(
        Uri uri,
        T request,
        JsonTypeInfo<T> typeInfo,
        CancellationToken token)
    {
        using var content = RequestEncoding.Form(request, typeInfo);
        using var response = await _apiClient.PostAsync(uri, content, token).ConfigureAwait(false);
        return await ReadSiteDocumentAsync(response, token).ConfigureAwait(false);
    }

    private static async Task<HtmlDocument> ReadSiteDocumentAsync(HttpResponseMessage response, CancellationToken token)
    {
        _ = response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri is { } location && location.AbsolutePath is "/bounce_login.php")
            throw new UnauthorizedAccessException("An authenticated E-Hentai session is required.");
        var html = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        var document = new HtmlDocument();
        document.LoadHtml(html);
        if (document.DocumentNode.SelectSingleNode("//input[@type='password']") is not null)
            throw new UnauthorizedAccessException("An authenticated E-Hentai session is required.");
        return document;
    }

    public void Dispose()
    {
        if (_ownsClients)
        {
            _apiClient.Dispose();
            _imageClient.Dispose();
        }
    }
}
