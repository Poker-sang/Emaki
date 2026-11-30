using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using Misaki;

namespace Emaki;

internal sealed record GalleryUser(string Name, Uri WebsiteUri) : IUser
{
    public string Id => Name;

    public string Platform => EHentaiClient.PlatformKey;

    public string Description => "";

    public Uri? AppUri => null;

    public IReadOnlyCollection<IImageFrame> Avatar => [];

    public IReadOnlyDictionary<string, Uri> ContactInformation => ReadOnlyDictionary<string, Uri>.Empty;

    public IReadOnlyDictionary<string, object> AdditionalInfo => ReadOnlyDictionary<string, object>.Empty;

    public static GalleryUser FromArtistTag(string name) =>
        new(name, new Uri(EHentaiClient.GalleryBaseUri, $"tag/artist:{Uri.EscapeDataString(name)}"));

    public static GalleryUser FromUploader(string name) =>
        new(name, new Uri(EHentaiClient.GalleryBaseUri, $"uploader/{Uri.EscapeDataString(name)}"));
}
