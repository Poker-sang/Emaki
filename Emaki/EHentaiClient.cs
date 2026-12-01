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
    internal static readonly Uri GalleryBaseUri = new("https://e-hentai.org/");
    private static readonly Uri _ApiUri = new("https://api.e-hentai.org/api.php");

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

    public HttpClient GetApiClient() => _apiClient;

    public HttpClient GetImageDownloadClient() => _imageClient;

    /// <summary>
    /// Opens a display image or original file with the media client's session.
    /// The caller owns the returned stream.
    /// </summary>
    public Task<Stream> OpenImageAsync(ReaderImage image, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        return _imageClient.GetStreamAsync(image.Uri, token);
    }

    async Task<IArtworkInfo> IGetArtworkService.GetArtworkAsync(string id, CancellationToken token) =>
        await GetGalleryAsync(GalleryId.Parse(id), token).ConfigureAwait(false);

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
