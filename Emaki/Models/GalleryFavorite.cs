namespace Emaki;

public enum FavoriteSortOrder
{
    FavoritedTime,
    PublishedTime
}

/// <summary>
/// A favorite folder and its gallery count as reported by the favorites page.
/// </summary>
public sealed record FavoriteFolder(int Index, string Name, int Count);

/// <summary>
/// Membership and note from the gallery's favorite popup. For an unsaved gallery, Folder is the site's default selection.
/// </summary>
public sealed record GalleryFavorite(bool IsFavorite, int Folder, string Note);
