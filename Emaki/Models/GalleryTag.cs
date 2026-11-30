using Misaki;

namespace Emaki;

internal sealed record GalleryTag(ITagCategory Category, string Name) : ITag
{
    public string TranslatedName => "";

    public string Description => "";

    public static GalleryTag Parse(string tag)
    {
        var separator = tag.IndexOf(':');
        return separator > 0
            ? new(new TagCategory(tag[..separator]), tag[(separator + 1)..])
            : new(ITagCategory.Empty, tag);
    }
}
