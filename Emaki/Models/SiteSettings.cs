using System.Collections.Generic;

namespace Emaki;

public sealed record SiteProfile(int Id, string Name, bool IsSelected);

/// <summary>
/// Gallery preferences for the current site profile.
/// </summary>
public sealed record SiteSettings(
    IReadOnlyList<SiteProfile> Profiles,
    bool PreferJapaneseTitles,
    string? ListLayout,
    string? ThumbnailSize,
    int? ThumbnailRows);
