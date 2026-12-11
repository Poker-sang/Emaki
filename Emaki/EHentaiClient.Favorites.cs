using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Emaki.Net;
using Emaki.Net.Requests;
using HtmlAgilityPack;
using Misaki;

namespace Emaki;

public sealed partial class EHentaiClient : IPostFavoriteService
{
    /// <summary>
    /// Gets membership in the signed-in user's favorites.
    /// </summary>
    public async Task<bool> GetFavoriteAsync(GalleryId id, CancellationToken token = default) =>
        (await GetFavoriteEntryAsync(id, token).ConfigureAwait(false)).IsFavorite;

    /// <summary>
    /// Gets the gallery's membership, selected folder and note.
    /// </summary>
    public async Task<GalleryFavorite> GetFavoriteEntryAsync(GalleryId id, CancellationToken token = default)
    {
        var document = await GetDocumentAsync(GetFavoriteUri(id), token).ConfigureAwait(false);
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
        return new GalleryFavorite(isFavorite, selected is null ? 0 : selected[0] - '0', HtmlEntity.DeEntitize(note.InnerText));
    }

    /// <summary>
    /// Updates membership and returns the state confirmed by E-Hentai.
    /// </summary>
    public async Task<bool> PostFavoriteAsync(string id, bool favorite, CancellationToken token = default)
    {
        var gallery = GalleryId.Parse(id, Site);
        var current = await GetFavoriteEntryAsync(gallery, token).ConfigureAwait(false);
        if (current.IsFavorite == favorite)
            return favorite;
        var updated = await WriteFavoriteAsync(gallery, favorite ? current.Folder : null, current.Note, token).ConfigureAwait(false);
        return updated.IsFavorite;
    }

    /// <summary>
    /// Saves the gallery in a folder and reads the resulting entry. A null note preserves its current text.
    /// </summary>
    public async Task<GalleryFavorite> SetFavoriteEntryAsync(
        GalleryId id,
        int folder,
        string? note = null,
        CancellationToken token = default)
    {
        if (folder is < 0 or > 9)
            throw new ArgumentOutOfRangeException(nameof(folder));
        var current = await GetFavoriteEntryAsync(id, token).ConfigureAwait(false);
        note ??= current.Note;
        return current.IsFavorite && current.Folder == folder && current.Note == note
            ? current
            : await WriteFavoriteAsync(id, folder, note, token).ConfigureAwait(false);
    }

    /// <summary>
    /// Removes the gallery from favorites and reads the confirmed membership.
    /// </summary>
    public async Task<GalleryFavorite> RemoveFavoriteEntryAsync(GalleryId id, CancellationToken token = default)
    {
        var current = await GetFavoriteEntryAsync(id, token).ConfigureAwait(false);
        return current.IsFavorite
            ? await WriteFavoriteAsync(id, null, current.Note, token).ConfigureAwait(false)
            : current;
    }

    private async Task<GalleryFavorite> WriteFavoriteAsync(GalleryId id, int? folder, string note, CancellationToken token)
    {
        var request = new FavoriteFormRequest(folder, note);
        _ = await PostSiteFormAsync(GetFavoriteUri(id), request, EmakiJsonSerializerContext.Default.FavoriteFormRequest, token)
            .ConfigureAwait(false);
        return await GetFavoriteEntryAsync(id, token).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads the names and gallery counts of the ten user-defined favorite folders.
    /// </summary>
    public async Task<IReadOnlyList<FavoriteFolder>> GetFavoriteFoldersAsync(CancellationToken token = default)
    {
        var document = await GetDocumentAsync(new Uri(GallerySites.BaseUri(Site), "favorites.php"), token).ConfigureAwait(false);
        var boxes = document.DocumentNode.Descendants("div")
            .Where(node => node.HasClass("fp") && node.ParentNode?.HasClass("nosel") is true)
            .ToArray();
        // The last box, when present, is the aggregate link for all favorites.
        if (boxes.Length is not (10 or 11))
            throw new InvalidDataException("The favorites page is missing its ten folder counters.");
        var folders = new FavoriteFolder[10];
        for (var index = 0; index < folders.Length; ++index)
        {
            var fields = boxes[index].Elements("div").ToArray();
            if (fields.Length < 2 || !int.TryParse(HtmlEntity.DeEntitize(fields[0].InnerText).Trim(),
                    NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var count))
                throw new InvalidDataException("The favorites page returned an invalid folder counter.");
            folders[index] = new FavoriteFolder(index, HtmlEntity.DeEntitize(fields[^1].InnerText).Trim(), count);
        }
        return folders;
    }

    /// <summary>
    /// Changes the site's favorites sorting preference and returns the selected order.
    /// </summary>
    public async Task<FavoriteSortOrder> SetFavoriteSortAsync(FavoriteSortOrder sort, CancellationToken token = default)
    {
        var option = sort switch
        {
            FavoriteSortOrder.FavoritedTime => "fs_f",
            FavoriteSortOrder.PublishedTime => "fs_p",
            _ => throw new ArgumentOutOfRangeException(nameof(sort))
        };
        var uri = RequestEncoding.Query(
            new Uri(GallerySites.BaseUri(Site), "favorites.php"),
            new FavoriteSortQuery(option),
            EmakiJsonSerializerContext.Default.FavoriteSortQuery);
        var document = await GetDocumentAsync(uri, token).ConfigureAwait(false);
        return ReadFavoriteSort(document) ?? throw new InvalidDataException("The favorites page omitted its selected sort order.");
    }

    private static FavoriteSortOrder? ReadFavoriteSort(HtmlDocument document) =>
        document.DocumentNode.Descendants().FirstOrDefault(node => node.HasClass("searchnav"))
            ?.Descendants("option").Where(node => node.Attributes.Contains("selected"))
            .Select(node => HtmlEntity.DeEntitize(node.InnerText).Trim())
            .Select(text => text switch
            {
                "Published Time" => FavoriteSortOrder.PublishedTime,
                "Favorited Time" => FavoriteSortOrder.FavoritedTime,
                _ => (FavoriteSortOrder?) null
            }).FirstOrDefault(sort => sort.HasValue);

    private static Uri GetFavoriteUri(GalleryId id)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(id.Gid);
        return RequestEncoding.Query(
            new Uri(GallerySites.BaseUri(id.Site), "gallerypopups.php"),
            new GalleryQuery(id.Gid, id.Token, "addfav"),
            EmakiJsonSerializerContext.Default.GalleryQuery);
    }
}
