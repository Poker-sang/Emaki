using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using HtmlAgilityPack;
using Misaki;

namespace Emaki;

public sealed partial class EHentaiClient : IPostFavoriteService
{
    /// <summary>
    /// Gets membership in the signed-in user's favorites.
    /// </summary>
    public async Task<bool> GetFavoriteAsync(GalleryId id, CancellationToken token = default) =>
        (await GetFavoriteFormAsync(GetFavoriteUri(id), token).ConfigureAwait(false)).IsFavorite;

    /// <summary>
    /// Updates membership and returns the favorite state confirmed by E-Hentai.
    /// </summary>
    public async Task<bool> PostFavoriteAsync(string id, bool favorite, CancellationToken token = default)
    {
        var uri = GetFavoriteUri(GalleryId.Parse(id));
        var form = await GetFavoriteFormAsync(uri, token).ConfigureAwait(false);
        if (form.IsFavorite == favorite)
            return favorite;

        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["favcat"] = favorite ? form.Category : "favdel",
            ["favnote"] = form.Note,
            ["apply"] = favorite ? "Add to Favorites" : "Apply Changes",
            ["update"] = "1"
        });
        using var response = await _apiClient.PostAsync(uri, content, token).ConfigureAwait(false);
        _ = response.EnsureSuccessStatusCode();
        return (await GetFavoriteFormAsync(uri, token).ConfigureAwait(false)).IsFavorite;
    }

    private static Uri GetFavoriteUri(GalleryId id)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(id.Gid);
        return new Uri(GalleryBaseUri, FormattableString.Invariant($"gallerypopups.php?gid={id.Gid}&t={id.Token}&act=addfav"));
    }

    private async Task<(bool IsFavorite, string Category, string Note)> GetFavoriteFormAsync(Uri uri, CancellationToken token)
    {
        var document = await GetDocumentAsync(uri, token).ConfigureAwait(false);
        if (document.DocumentNode.SelectSingleNode("//input[@type='password']") is not null)
            throw new UnauthorizedAccessException("An authenticated E-Hentai session is required to access favorites.");
        if (document.GetElementbyId("galpop") is not { } form)
            throw new InvalidDataException("The favorites form is missing.");

        var options = form.Descendants("input")
            .Where(node => node.GetAttributeValue("name", "") is "favcat" && node.GetAttributeValue("type", "") is "radio")
            .ToArray();
        var categories = options.Select(node => node.GetAttributeValue("value", "")).ToHashSet(StringComparer.Ordinal);
        // All ten folders also appear on an unsaved gallery. Only a saved gallery offers removal.
        var isFavorite = categories.Remove("favdel");
        if (categories.Count is not 10 || categories.Any(value => value.Length is not 1 || !char.IsAsciiDigit(value[0]))
            || options.Length != categories.Count + (isFavorite ? 1 : 0))
            throw new InvalidDataException("The favorites form has an unrecognized set of folders.");
        var selected = options.SingleOrDefault(node => node.Attributes.Contains("checked"))?.GetAttributeValue("value", "");
        if (selected is not null && !categories.Contains(selected))
            throw new InvalidDataException("The favorites form selected an unknown folder.");
        var note = form.SelectSingleNode(".//textarea[@name='favnote']")
            ?? throw new InvalidDataException("The favorites form is missing its note.");
        return (isFavorite, selected ?? "0", HtmlEntity.DeEntitize(note.InnerText));
    }
}
