using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Emaki.Net.Requests;

// Both metadata commands identify their inputs with positional arrays.
// The third value is present only for a reader page.
[JsonConverter(typeof(GalleryLookupConverter))]
internal readonly record struct GalleryLookup(long Gid, string Token, int? PageNumber = null)
{
    public override string ToString() => nameof(GalleryLookup);
}

internal sealed class GalleryLookupConverter : JsonConverter<GalleryLookup>
{
    public override GalleryLookup Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        throw new NotSupportedException("Gallery lookup arrays are only sent in requests.");

    public override void Write(Utf8JsonWriter writer, GalleryLookup value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        writer.WriteNumberValue(value.Gid);
        writer.WriteStringValue(value.Token);
        if (value.PageNumber is { } number)
            writer.WriteNumberValue(number);
        writer.WriteEndArray();
    }
}
