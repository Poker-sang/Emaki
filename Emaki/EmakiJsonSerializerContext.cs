using System.Text.Json.Serialization;

namespace Emaki;

[JsonSourceGenerationOptions(NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(Gallery))]
internal partial class EmakiJsonSerializerContext : JsonSerializerContext;
