using System.Collections.Generic;

namespace Emaki;

public sealed record UserTagSetInfo(int Id, string Name);

public sealed record UserTagOptions(bool Watched, bool Hidden, int Weight = 10, string? Color = null);

public sealed record UserTag(int Id, string Name, UserTagOptions Options);

/// <summary>
/// A My Tags page, including its available tag sets and the settings of the selected set.
/// </summary>
public sealed record UserTagSet(
    int Id,
    IReadOnlyList<UserTagSetInfo> Sets,
    bool Enabled,
    string? Color,
    IReadOnlyList<UserTag> Tags,
    GalleryApiSession? Session);
