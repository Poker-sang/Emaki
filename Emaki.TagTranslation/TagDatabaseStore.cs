using System;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Emaki.TagTranslation;

/// <summary>
/// Opens and updates a local copy of the EhTagTranslation text database.
/// The caller owns the HTTP client and chooses the cache directory.
/// </summary>
public sealed class TagDatabaseStore
{
    private const string ReleaseRoot = "https://raw.githubusercontent.com/EhTagTranslation/DatabaseReleases/master/";
    private const string ContentsRoot = "https://api.github.com/repos/EhTagTranslation/DatabaseReleases/contents/";
    private const string DatabaseFileName = "db.text.json.gz";

    private readonly HttpClient _httpClient;
    private readonly string _cachePath;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile TagDatabase? _database;

    /// <summary>
    /// Creates a store that uses <paramref name="httpClient"/> to download releases
    /// and keeps its compressed database in <paramref name="cacheDirectory"/>.
    /// </summary>
    public TagDatabaseStore(HttpClient httpClient, string cacheDirectory)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheDirectory);
        _httpClient = httpClient;
        _cachePath = Path.Combine(Path.GetFullPath(cacheDirectory), DatabaseFileName);
    }

    /// <summary>
    /// Returns the current snapshot, opening the disk cache on first use.
    /// Downloads a release when the disk cache is missing or unreadable as a database.
    /// </summary>
    public Task<TagDatabase> OpenAsync(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        return _database is { } current
            ? Task.FromResult(current)
            : OpenOrUpdateAsync(false, token);
    }

    /// <summary>
    /// Checks the upstream revision and downloads changed data. A failed or canceled
    /// update leaves the last successfully opened snapshot available.
    /// </summary>
    public Task<TagDatabase> UpdateAsync(CancellationToken token = default) =>
        OpenOrUpdateAsync(true, token);

    private async Task<TagDatabase> OpenOrUpdateAsync(bool checkRevision, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            _database ??= await TryOpenCacheAsync(token).ConfigureAwait(false);
            string? revision = null;
            if (_database is { } current)
            {
                if (!checkRevision)
                    return current;

                using var response = await GetReleaseFileAsync("sha", HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false);
                _ = response.EnsureSuccessStatusCode();
                revision = (await response.Content.ReadAsStringAsync(token).ConfigureAwait(false)).Trim();
                if (!TagDatabase.IsValidRevision(revision))
                    throw new InvalidDataException("The released database revision is not a Git SHA.");
                if (revision.Equals(current.Revision, StringComparison.OrdinalIgnoreCase))
                    return current;
            }

            var database = await DownloadAsync(revision, token).ConfigureAwait(false);
            _database = database;
            return database;
        }
        finally
        {
            _ = _gate.Release();
        }
    }

    private async Task<TagDatabase?> TryOpenCacheAsync(CancellationToken token)
    {
        try
        {
            using var file = new FileStream(
                _cachePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read | FileShare.Delete,
                4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            return await ReadCompressedAsync(file, token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or InvalidDataException)
        {
            return null;
        }
    }

    private async Task<TagDatabase> DownloadAsync(string? revision, CancellationToken token)
    {
        using var response = await GetReleaseFileAsync(
            DatabaseFileName,
            HttpCompletionOption.ResponseHeadersRead,
            token).ConfigureAwait(false);
        _ = response.EnsureSuccessStatusCode();

        var directory = Path.GetDirectoryName(_cachePath)!;
        _ = Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, Path.GetRandomFileName());
        var temporary = new FileStream(
            temporaryPath,
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.None,
            4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        try
        {
            TagDatabase database;
            using (temporary)
            {
                await response.Content.CopyToAsync(temporary, token).ConfigureAwait(false);
                temporary.Position = 0;
                database = await ReadCompressedAsync(temporary, token).ConfigureAwait(false);
            }

            if (revision is not null && !revision.Equals(database.Revision, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The downloaded database does not match the advertised revision.");

            token.ThrowIfCancellationRequested();
            File.Move(temporaryPath, _cachePath, true);
            return database;
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    private async Task<HttpResponseMessage> GetReleaseFileAsync(
        string file,
        HttpCompletionOption completion,
        CancellationToken token)
    {
        try
        {
            return await _httpClient.GetAsync(ReleaseRoot + file, completion, token).ConfigureAwait(false);
        }
        catch (HttpRequestException exception) when (exception.HttpRequestError is
            HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError)
        {
            token.ThrowIfCancellationRequested();
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{ContentsRoot}{file}?ref=master");
            request.Headers.Accept.ParseAdd("application/vnd.github.raw+json");
            if (_httpClient.DefaultRequestHeaders.UserAgent.Count is 0)
                request.Headers.UserAgent.ParseAdd("Emaki.TagTranslation");
            return await _httpClient.SendAsync(request, completion, token).ConfigureAwait(false);
        }
    }

    private static async Task<TagDatabase> ReadCompressedAsync(Stream file, CancellationToken token)
    {
        using var json = new GZipStream(file, CompressionMode.Decompress, true);
        return await TagDatabase.LoadAsync(json, token).ConfigureAwait(false);
    }
}
