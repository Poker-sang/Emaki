using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using HtmlAgilityPack;
using Misaki;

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

    public EHentaiClient() : this(new HttpClient(), new HttpClient())
    {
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

    async Task<IArtworkInfo> IGetArtworkService.GetArtworkAsync(string id, CancellationToken token) =>
        await GetGalleryAsync(GalleryId.Parse(id), token).ConfigureAwait(false);

    private async Task<HtmlDocument> GetDocumentAsync(Uri uri, CancellationToken token)
    {
        var html = await _apiClient.GetStringAsync(uri, token).ConfigureAwait(false);
        var document = new HtmlDocument();
        document.LoadHtml(html);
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
