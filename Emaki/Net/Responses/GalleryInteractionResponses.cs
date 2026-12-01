using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Emaki.Net.Responses;

internal sealed class RateGalleryResponse : ApiResponse
{
    [JsonPropertyName("rating_usr")]
    [JsonConverter(typeof(RatingNumberConverter))]
    public double? UserRating { get; init; }

    [JsonPropertyName("rating_cnt")]
    [JsonConverter(typeof(VoteCountConverter))]
    public int? VoteCount { get; init; }

    [JsonPropertyName("rating_avg")]
    [JsonConverter(typeof(RatingNumberConverter))]
    public double? Average { get; init; }

    public GalleryRating GetRating() => new(
        UserRating ?? throw new InvalidDataException("Invalid rating_usr in the API response."),
        VoteCount ?? throw new InvalidDataException("Invalid rating_cnt in the API response."),
        Average ?? throw new InvalidDataException("Invalid rating_avg in the API response."));
}

internal sealed class VoteCommentResponse : ApiResponse
{
    [JsonPropertyName("comment_score")]
    [JsonConverter(typeof(VoteCountConverter))]
    public int? Score { get; init; }
}

internal sealed class SuggestTagsResponse : ApiResponse
{
    [JsonPropertyName("tags")]
    [JsonConverter(typeof(SuggestedTagsConverter))]
    public Dictionary<string, SuggestedTag?>? Tags { get; init; }
}

internal sealed class SuggestedTag
{
    [JsonPropertyName("ns")]
    public required string? Namespace { get; init; }

    [JsonPropertyName("tn")]
    public required string Name { get; init; }
}

internal sealed class VoteCountConverter : JsonConverter<int?>
{
    public override int? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        return reader.TokenType switch
        {
            JsonTokenType.Number when reader.TryGetInt32(out var count) => count,
            JsonTokenType.String when int.TryParse(reader.GetString(),
                NumberStyles.Integer | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var count) => count,
            JsonTokenType.Null => null,
            _ => throw new InvalidDataException("Invalid vote count in the API response.")
        };
    }

    public override void Write(Utf8JsonWriter writer, int? value, JsonSerializerOptions options)
    {
        if (value is { } count)
            writer.WriteNumberValue(count);
        else
            writer.WriteNullValue();
    }
}

internal sealed class RatingNumberConverter : JsonConverter<double?>
{
    public override double? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType is JsonTokenType.Null)
            return null;
        var rating = reader.TokenType switch
        {
            JsonTokenType.Number => reader.GetDouble(),
            JsonTokenType.String when double.TryParse(reader.GetString(),
                NumberStyles.Float, CultureInfo.InvariantCulture, out var value) => value,
            _ => throw new InvalidDataException("Invalid gallery rating in the API response.")
        };
        return double.IsFinite(rating) ? rating : throw new InvalidDataException("The gallery rating must be finite.");
    }

    public override void Write(Utf8JsonWriter writer, double? value, JsonSerializerOptions options)
    {
        if (value is { } rating)
            writer.WriteNumberValue(rating);
        else
            writer.WriteNullValue();
    }
}

internal sealed class SuggestedTagsConverter : JsonConverter<Dictionary<string, SuggestedTag?>>
{
    public override Dictionary<string, SuggestedTag?> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        // The API sends an empty array in place of its ID-keyed object when it has no suggestions.
        if (reader.TokenType == JsonTokenType.StartArray)
        {
            if (reader.Read() && reader.TokenType == JsonTokenType.EndArray)
                return [];
            throw new InvalidDataException("Expected an empty array of tag suggestions.");
        }
        if (reader.TokenType != JsonTokenType.StartObject)
            throw new InvalidDataException("Invalid tag suggestions.");
        return JsonSerializer.Deserialize(ref reader, EmakiJsonSerializerContext.Default.DictionaryStringSuggestedTag)!;
    }

    public override void Write(Utf8JsonWriter writer, Dictionary<string, SuggestedTag?> value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, value, EmakiJsonSerializerContext.Default.DictionaryStringSuggestedTag);
}
