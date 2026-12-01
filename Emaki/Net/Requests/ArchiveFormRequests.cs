using System;
using System.Text.Json.Serialization;

namespace Emaki.Net.Requests;

internal sealed class UnlockArchiveRequest(GalleryArchiveFormat format)
{
    [JsonPropertyName("dltype")]
    public string Type => format switch
    {
        GalleryArchiveFormat.Original => "org",
        GalleryArchiveFormat.Resampled => "res",
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    [JsonPropertyName("dlcheck")]
    public string Apply => format is GalleryArchiveFormat.Original ? "Download Original Archive" : "Download Resample Archive";
}

internal sealed class CancelArchiveRequest
{
    [JsonPropertyName("invalidate_sessions")]
    public int InvalidateSessions => 1;
}

internal sealed record HathDownloadRequest([property: JsonPropertyName("hathdl_xres")] string Resolution);
