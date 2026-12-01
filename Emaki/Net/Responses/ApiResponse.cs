using System.IO;
using System.Text.Json.Serialization;

namespace Emaki.Net.Responses;

internal class ApiResponse
{
    [JsonPropertyName("error")]
    public string? Error
    {
        get;
        init => field = value ?? throw new InvalidDataException("E-Hentai returned a null error message.");
    }

    internal void ThrowIfError(long? galleryId = null)
    {
        if (Error is null)
            return;

        var source = galleryId is { } id ? $"Gallery {id}" : "E-Hentai";
        throw new InvalidDataException($"{source}: {Error}");
    }
}
