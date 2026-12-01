using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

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
        foreach (var batch in requested.Distinct().Chunk(MaxBatchSize))
        {
            var pairs = new JsonArray();
            foreach (var id in batch)
                pairs.Add((JsonNode) new JsonArray(id.Gid, id.Token));
            using var response = await PostApiAsync(new JsonObject
            {
                ["method"] = "gdata",
                ["gidlist"] = pairs,
                ["namespace"] = 1
            }, token).ConfigureAwait(false);

            foreach (var entry in ReadArray(response, "gmetadata").EnumerateArray())
            {
                ThrowOnApiError(entry);
                var gallery = entry.Deserialize(EmakiJsonSerializerContext.Default.Gallery)
                    ?? throw new InvalidDataException("Missing gallery metadata.");
                var id = new GalleryId(gallery.Gid, gallery.GalleryToken);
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
        var requested = new (long Gid, string PageToken, int Number)[pageUris.Count];
        for (var i = 0; i < requested.Length; ++i)
        {
            if (pageUris[i] is not { } uri || !TryParsePageUri(uri, out var gid, out var pageToken, out var number))
                throw new ArgumentException("Expected an E-Hentai reader page URL.", nameof(pageUris));
            requested[i] = (gid, pageToken.ToLowerInvariant(), number);
        }

        var galleries = new Dictionary<long, GalleryId>();
        foreach (var batch in requested.Distinct().Chunk(MaxBatchSize))
        {
            var pages = new JsonArray();
            foreach (var page in batch)
                pages.Add((JsonNode) new JsonArray(page.Gid, page.PageToken, page.Number));
            using var response = await PostApiAsync(new JsonObject
            {
                ["method"] = "gtoken",
                ["pagelist"] = pages
            }, token).ConfigureAwait(false);

            // E-Hentai can return a single token for several requested pages in the same gallery.
            var expected = batch.CountBy(page => page.Gid).ToDictionary();
            var received = new HashSet<long>();
            foreach (var entry in ReadArray(response, "tokenlist").EnumerateArray())
            {
                ThrowOnApiError(entry);
                if (!entry.TryGetProperty("gid", out var number) || number.ValueKind is not JsonValueKind.Number || !number.TryGetInt64(out var gid)
                    || !expected.TryGetValue(gid, out var count) || count is 0
                    || !entry.TryGetProperty("token", out var accessToken) || accessToken.ValueKind is not JsonValueKind.String
                    || accessToken.GetString() is not { } value || !GalleryId.IsValidToken(value))
                    throw new InvalidDataException("The gallery token response was invalid.");
                var id = new GalleryId(gid, value);
                if (galleries.TryGetValue(gid, out var previous) && previous != id)
                    throw new InvalidDataException("E-Hentai returned conflicting tokens for the same gallery.");
                galleries[gid] = id;
                expected[gid] = count - 1;
                _ = received.Add(gid);
            }
            if (received.Count != expected.Count)
                throw new InvalidDataException("E-Hentai omitted a requested gallery token.");
        }
        return requested.Select(page => galleries[page.Gid]).ToArray();
    }

    private async Task<JsonDocument> PostApiAsync(JsonObject payload, CancellationToken token)
    {
        await WaitForApiSlotAsync(token).ConfigureAwait(false);
        using var content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await _apiClient.PostAsync(_ApiUri, content, token).ConfigureAwait(false);
        _ = response.EnsureSuccessStatusCode();
        using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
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

    private static JsonElement ReadArray(JsonDocument document, string key)
    {
        var root = document.RootElement;
        ThrowOnApiError(root);
        return root.TryGetProperty(key, out var entries) && entries.ValueKind is JsonValueKind.Array
            ? entries
            : throw new InvalidDataException($"E-Hentai returned no {key} array.");
    }

    private static void ThrowOnApiError(JsonElement item)
    {
        if (item.ValueKind is not JsonValueKind.Object)
            throw new InvalidDataException("Expected an object in the API response.");
        if (item.TryGetProperty("error", out var error))
        {
            var source = item.TryGetProperty("gid", out var gid) ? $"Gallery {gid}" : "E-Hentai";
            throw new InvalidDataException($"{source}: {error}");
        }
    }
}
