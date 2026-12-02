using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Emaki.Net.Responses;

internal sealed class GalleryDataResponse : ApiResponse
{
    [JsonPropertyName("gmetadata")]
    public GalleryDataEntry[]? Entries { get; init; }
}

[JsonConverter(typeof(GalleryDataEntryConverter))]
internal readonly record struct GalleryDataEntry(Gallery Gallery);

internal sealed class GalleryDataEntryConverter : JsonConverter<GalleryDataEntry>
{
    public override GalleryDataEntry Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType is not JsonTokenType.StartObject)
            throw new JsonException("Expected a gallery metadata entry.");

        // An unsuccessful entry has only a gallery number and an error. It cannot satisfy Gallery's required members.
        var properties = reader;
        while (properties.Read() && properties.TokenType is JsonTokenType.PropertyName)
        {
            if (properties.ValueTextEquals("error"u8))
            {
                var failure = JsonSerializer.Deserialize(ref reader, EmakiJsonSerializerContext.Default.GalleryTokenEntry)!;
                failure.ThrowIfError(failure.Gid);
                throw new JsonException("The gallery metadata entry contains an invalid error.");
            }
            if (!properties.TrySkip())
                throw new JsonException("Incomplete gallery metadata entry.");
        }
        var gallery = JsonSerializer.Deserialize(ref reader, EmakiJsonSerializerContext.Default.Gallery)
            ?? throw new JsonException("Expected gallery metadata.");
        return new GalleryDataEntry(gallery);
    }

    public override void Write(Utf8JsonWriter writer, GalleryDataEntry value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, value.Gallery, EmakiJsonSerializerContext.Default.Gallery);
}
