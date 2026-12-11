using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Emaki.Net;

internal sealed class ImageReferrerHandler(Func<GallerySite> getSite, HttpMessageHandler innerHandler)
    : DelegatingHandler(innerHandler)
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        SetReferrer(request);
        return base.SendAsync(request, token);
    }

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken token)
    {
        SetReferrer(request);
        return base.Send(request, token);
    }

    private void SetReferrer(HttpRequestMessage request) =>
        request.Headers.Referrer ??= GallerySites.BaseUri(
            GallerySites.TryGetSite(request.RequestUri!, out var site) ? site : getSite());
}
