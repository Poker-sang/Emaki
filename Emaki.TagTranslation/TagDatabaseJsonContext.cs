using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Emaki.TagTranslation;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    AllowDuplicateProperties = false)]
[JsonSerializable(typeof(TagDatabaseDocument))]
internal partial class TagDatabaseJsonContext : JsonSerializerContext;

internal sealed class TagDatabaseDocument
{
    public int Version { get; init; }

    public TagDatabaseCommit? Head { get; init; }

    public List<TagNamespaceDocument?>? Data { get; init; }
}

internal sealed class TagDatabaseCommit
{
    public string? Sha { get; init; }
}

internal sealed class TagNamespaceDocument
{
    public string? Namespace { get; init; }

    public Dictionary<string, TagTranslationDocument?>? Data { get; init; }
}

internal sealed class TagTranslationDocument
{
    public string? Name { get; init; }
}
