using System.Globalization;
using System.Text.Json.Serialization;

namespace Emaki.Net.Requests;

internal sealed class FavoriteFormRequest(int? folder, string note)
{
    [JsonPropertyName("favcat")]
    public string Category => folder?.ToString(CultureInfo.InvariantCulture) ?? "favdel";

    [JsonPropertyName("favnote")]
    public string Note => note;

    [JsonPropertyName("apply")]
    public string Apply => folder.HasValue ? "Add to Favorites" : "Apply Changes";

    [JsonPropertyName("update")]
    public int Update => 1;
}
