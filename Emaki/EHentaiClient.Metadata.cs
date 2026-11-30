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
        var batchCount = 0;
        foreach (var batch in requested.Distinct().Chunk(MaxBatchSize))
        {
            // The public API recommends a five-second pause after four or five sequential requests.
            if (batchCount > 0 && batchCount % 4 is 0)
                await Task.Delay(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
            ++batchCount;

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
        if (!TryParsePageUri(pageUri, out var gid, out var pageToken, out var number))
            throw new ArgumentException("Expected an E-Hentai reader page URL.", nameof(pageUri));
        using var response = await PostApiAsync(new JsonObject
        {
            ["method"] = "gtoken",
            ["pagelist"] = new JsonArray(new JsonArray(gid, pageToken, number))
        }, token).ConfigureAwait(false);

        var entries = ReadArray(response, "tokenlist");
        if (entries.GetArrayLength() != 1)
            throw new InvalidDataException("Expected one gallery token.");
        var entry = entries[0];
        ThrowOnApiError(entry);
        if (!entry.TryGetProperty("gid", out var galleryNumber) || galleryNumber.GetInt64() != gid
            || !entry.TryGetProperty("token", out var accessToken) || accessToken.GetString() is not { } value || !GalleryId.IsValidToken(value))
            throw new InvalidDataException("The gallery token response was invalid.");
        return new GalleryId(gid, value);
    }

    private async Task<JsonDocument> PostApiAsync(JsonObject payload, CancellationToken token)
    {
        using var content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await _apiClient.PostAsync(_ApiUri, content, token).ConfigureAwait(false);
        _ = response.EnsureSuccessStatusCode();
        using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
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
