namespace Emaki.TagTranslation;

/// <summary>
/// An E-Hentai tag and its Chinese display name from EhTagTranslation.
/// </summary>
public sealed record TranslatedTag(
    string Namespace,
    string Name,
    string TranslatedName);
