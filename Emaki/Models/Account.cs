using System;

namespace Emaki;

public sealed record ForumProfile(long MemberId, string DisplayName, string? SignedInUser, Uri? Avatar);

/// <summary>
/// The viewing allowance shown on the account home page. ResetCost is in GP.
/// </summary>
public sealed record ImageQuota(long? Used, long? Limit, long? ResetCost, bool CanReset);

public sealed record AccountBalance(decimal? Credits, decimal? GalleryPoints, decimal? Hath);

public sealed record DawnEvent(string Message, Uri? EventUri);
