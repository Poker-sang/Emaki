using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Emaki.Net;

internal static class RequestEncoding
{
    internal static FormUrlEncodedContent Form<T>(T request, JsonTypeInfo<T> typeInfo) =>
        new(Fields(request, typeInfo));

    internal static Uri Query<T>(Uri uri, T request, JsonTypeInfo<T> typeInfo)
    {
        var fields = Fields(request, typeInfo).ToArray();
        if (fields.Length is 0)
            return uri;

        var parts = new List<string>();
        if (uri.Query.Length > 1)
        {
            var replaced = fields.Select(field => field.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            // Reader links may already carry signed values. Only re-encode fields the request sets.
            foreach (var part in uri.Query[1..].Split('&'))
            {
                var separator = part.IndexOf('=');
                var name = separator < 0 ? part : part[..separator];
                if (!replaced.Contains(WebUtility.UrlDecode(name)))
                    parts.Add(part);
            }
        }

        foreach (var (key, value) in fields)
            parts.Add($"{Uri.EscapeDataString(key)}={Uri.EscapeDataString(value)}");
        return new UriBuilder(uri)
        {
            Query = string.Join('&', parts)
        }.Uri;
    }

    internal static IEnumerable<KeyValuePair<string, string>> Fields<T>(T request, JsonTypeInfo<T> typeInfo)
    {
        foreach (var property in JsonSerializer.SerializeToElement(request, typeInfo).EnumerateObject())
        {
            var value = property.Value;
            if (value.ValueKind is JsonValueKind.Null)
                continue;
            var text = value.ValueKind switch
            {
                JsonValueKind.String => value.GetString()!,
                JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
                _ => throw new InvalidOperationException($"Request field '{property.Name}' must be a scalar.")
            };
            yield return KeyValuePair.Create(property.Name, text);
        }
    }
}
