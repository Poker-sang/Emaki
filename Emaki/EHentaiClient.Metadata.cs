using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;
using Emaki.Net.Requests;
using Emaki.Net.Responses;

namespace Emaki;

public sealed partial class EHentaiClient
{
    private const int MaxBatchSize = 25;
    private readonly Queue<long> _apiRequestTimes = new();

    public async Task<Gallery> GetGalleryAsync(GalleryId id, CancellationToken token = default) =>
        (await GetGalleriesAsync([id], token).ConfigureAwait(false))[0];

    /// <summary>
    /// Loads metadata in batches of 25. Preserves input order, including duplicates.
    /// </summary>
    public async Task<IReadOnlyList<Gallery>> GetGalleriesAsync(IReadOnlyList<GalleryId> ids, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        token.ThrowIfCancellationRequested();
        var requested = ids.ToArray();
        if (requested.Any(id => id.Gid <= 0))
            throw new ArgumentException("Every gallery requires a number and a token.", nameof(ids));

        var galleries = new Dictionary<GalleryId, Gallery>();
        foreach (var batch in requested.Distinct().GroupBy(id => id.Site).SelectMany(group => group.Chunk(MaxBatchSize)))
        {
            var request = new GalleryDataRequest(batch);
            var response = await PostApiAsync(
                request,
                EmakiJsonSerializerContext.Default.GalleryDataRequest,
                EmakiJsonSerializerContext.Default.GalleryDataResponse,
                token).ConfigureAwait(false);
            var entries = response.Entries ?? throw new InvalidDataException("E-Hentai returned no gallery metadata list.");
            foreach (var entry in entries)
            {
                var gallery = entry.Gallery;
                gallery.Site = batch[0].Site;
                var id = gallery.Identifier;
                if (!batch.Contains(id) || !galleries.TryAdd(id, gallery))
                    throw new InvalidDataException($"Unexpected gallery in metadata response: {id.Gid}.");
            }
            if (batch.Any(id => !galleries.ContainsKey(id)))
                throw new InvalidDataException("E-Hentai omitted a requested gallery.");
        }
        return requested.Select(id => galleries[id]).ToArray();
    }

    /// <summary>
    /// Resolves the token required for metadata lookups from a reader page URL.
    /// </summary>
    public async Task<GalleryId> ResolveGalleryIdAsync(Uri pageUri, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(pageUri);
        return (await ResolveGalleryIdsAsync([pageUri], token).ConfigureAwait(false))[0];
    }

    /// <summary>
    /// Resolves reader links in batches of 25, preserving the input order and repeated links.
    /// </summary>
    public async Task<IReadOnlyList<GalleryId>> ResolveGalleryIdsAsync(IReadOnlyList<Uri> pageUris, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(pageUris);
        token.ThrowIfCancellationRequested();
        var requested = new (GalleryLookup Page, GallerySite Site)[pageUris.Count];
        for (var i = 0; i < requested.Length; ++i)
        {
            if (pageUris[i] is not { } uri || !TryParsePageUri(uri, out var site, out var gid, out var pageToken, out var number))
                throw new ArgumentException("Expected an E-Hentai or ExHentai reader URL.", nameof(pageUris));
            requested[i] = (new GalleryLookup(gid, pageToken.ToLowerInvariant(), number), site);
        }

        var galleries = new Dictionary<long, GalleryId>();
        foreach (var batch in requested.Select(item => item.Page).Distinct().Chunk(MaxBatchSize))
        {
            var request = new GalleryTokensRequest(batch);
            var response = await PostApiAsync(
                request,
                EmakiJsonSerializerContext.Default.GalleryTokensRequest,
                EmakiJsonSerializerContext.Default.GalleryTokensResponse,
                token).ConfigureAwait(false);
            var entries = response.Entries ?? throw new InvalidDataException("E-Hentai returned no gallery token list.");

            // E-Hentai can return a single token for several requested pages in the same gallery.
            var expected = batch.CountBy(page => page.Gid).ToDictionary();
            var received = new HashSet<long>();
            foreach (var entry in entries)
            {
                var id = entry?.GetGalleryId() ?? throw new InvalidDataException("The gallery token response contains an empty entry.");
                if (!expected.TryGetValue(id.Gid, out var count) || count is 0)
                    throw new InvalidDataException("E-Hentai returned an unexpected gallery token.");
                if (galleries.TryGetValue(id.Gid, out var previous) && previous != id)
                    throw new InvalidDataException("E-Hentai returned conflicting tokens for the same gallery.");
                galleries[id.Gid] = id;
                expected[id.Gid] = count - 1;
                _ = received.Add(id.Gid);
            }
            if (received.Count != expected.Count)
                throw new InvalidDataException("E-Hentai omitted a requested gallery token.");
        }
        return requested.Select(item => new GalleryId(item.Page.Gid, galleries[item.Page.Gid].Token, item.Site)).ToArray();
    }

    private async Task<TResponse> PostApiAsync<TRequest, TResponse>(
        TRequest request,
        JsonTypeInfo<TRequest> requestType,
        JsonTypeInfo<TResponse> responseType,
        CancellationToken token,
        GallerySite site = GallerySite.EHentai)
        where TRequest : ApiRequest
        where TResponse : ApiResponse
    {
        await WaitForApiSlotAsync(token).ConfigureAwait(false);
        using var content = JsonContent.Create(request, requestType);
        // The API treats a chunked body without Content-Length as an empty JSON request.
        await content.LoadIntoBufferAsync(token).ConfigureAwait(false);
        using var response = await _apiClient.PostAsync(GallerySites.ApiUri(site), content, token).ConfigureAwait(false);
        _ = response.EnsureSuccessStatusCode();
        using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        TResponse result;
        try
        {
            result = await JsonSerializer.DeserializeAsync(stream, responseType, token).ConfigureAwait(false)
                ?? throw new InvalidDataException($"E-Hentai returned a null response for {request.Method}.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"E-Hentai returned an invalid response for {request.Method}.", exception);
        }
        result.ThrowIfError();
        return result;
    }

    private async Task WaitForApiSlotAsync(CancellationToken token)
    {
        // The metadata API allows four to five requests per five seconds across both commands.
        const int interval = 5000;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            long wait;
            lock (_apiRequestTimes)
            {
                var now = Environment.TickCount64;
                while (_apiRequestTimes.TryPeek(out var oldest) && now - oldest >= interval)
                    _ = _apiRequestTimes.Dequeue();
                if (_apiRequestTimes.Count < 4)
                {
                    _apiRequestTimes.Enqueue(now);
                    return;
                }
                wait = interval - (now - _apiRequestTimes.Peek());
            }
            await Task.Delay(TimeSpan.FromMilliseconds(wait), token).ConfigureAwait(false);
        }
    }
}
