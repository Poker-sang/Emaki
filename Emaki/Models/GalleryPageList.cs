using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Misaki;

namespace Emaki;

internal sealed class GalleryPageList(Gallery gallery) : IPreloadableList<ISingleImage>
{
    private readonly SemaphoreSlim _loadGate = new(1);
    private volatile IReadOnlyList<ISingleImage>? _pages;

    public bool IsPreloaded => _pages is not null;

    public async ValueTask PreloadListAsync(IMisakiService service, CancellationToken token = default)
    {
        if (IsPreloaded)
            return;
        if (service is not EHentaiClient client)
            throw new ArgumentException("E-Hentai galleries require an E-Hentai client.", nameof(service));

        await _loadGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            _pages ??= await client.GetPagesAsync(gallery, token).ConfigureAwait(false);
        }
        finally
        {
            _ = _loadGate.Release();
        }
    }

    private IReadOnlyList<ISingleImage> Pages =>
        _pages ?? throw new InvalidOperationException("Preload the gallery pages before accessing them.");

    public int Count => Pages.Count;

    public ISingleImage this[int index] => Pages[index];

    public IEnumerator<ISingleImage> GetEnumerator() => Pages.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
