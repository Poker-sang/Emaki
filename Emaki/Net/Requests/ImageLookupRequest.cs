using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json.Serialization;

namespace Emaki.Net.Requests;

internal sealed class ImageLookupRequest(
    ReadOnlyMemory<byte> image,
    string fileName,
    bool similar,
    bool includeExpunged)
{
    [JsonPropertyName("f_sfile")]
    public string Action => "File Search";

    [JsonPropertyName("fs_similar")]
    public string? Similar => similar ? "on" : null;

    [JsonPropertyName("fs_exp")]
    public string? IncludeExpunged => includeExpunged ? "on" : null;

    internal MultipartFormDataContent ToContent()
    {
        var content = new MultipartFormDataContent();
        var file = new ReadOnlyMemoryContent(image);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        content.Add(file, "sfile", fileName);
        foreach (var (name, value) in RequestEncoding.Fields(this, EmakiJsonSerializerContext.Default.ImageLookupRequest))
            content.Add(new StringContent(value), name);
        return content;
    }
}
