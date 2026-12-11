using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;
using Emaki.Net;
using Emaki.Net.Requests;
using HtmlAgilityPack;

namespace Emaki;

public sealed partial class EHentaiClient
{
    public async Task<UserTagSet> GetUserTagSetAsync(int setId = 1, CancellationToken token = default) =>
        ReadUserTagSet(await GetDocumentAsync(TagSetUri(setId), token).ConfigureAwait(false), setId);

    public async Task<UserTagSet> UpdateUserTagSetAsync(
        int setId,
        string name,
        bool enabled,
        string? color = null,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(name);
        color = NormalizeTagColor(color);
        var request = new UpdateTagSetRequest(name, enabled, color);
        var result = await PostTagSetAsync(setId, request, EmakiJsonSerializerContext.Default.UpdateTagSetRequest, token)
            .ConfigureAwait(false);
        if (result.Enabled != enabled || result.Color != color
            || name.Length > 0 && result.Sets.First(s => s.Id == setId).Name != name)
            throw new InvalidDataException("The site did not confirm the requested tag set settings.");
        return result;
    }

    public async Task<UserTagSet> AddUserTagAsync(
        int setId,
        string tag,
        UserTagOptions options,
        CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        options = NormalizeTagOptions(options);
        var request = new AddUserTagRequest(tag, options);
        var result = await PostTagSetAsync(setId, request, EmakiJsonSerializerContext.Default.AddUserTagRequest, token)
            .ConfigureAwait(false);
        if (!result.Tags.Any(item => string.Equals(item.Name, tag, StringComparison.OrdinalIgnoreCase) && item.Options == options))
            throw new InvalidDataException("The site did not confirm the requested tag and its options.");
        return result;
    }

    public async Task<UserTagSet> RemoveUserTagAsync(int setId, int tagId, CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tagId);
        var request = new RemoveUserTagRequest(tagId);
        var result = await PostTagSetAsync(setId, request, EmakiJsonSerializerContext.Default.RemoveUserTagRequest, token)
            .ConfigureAwait(false);
        if (result.Tags.Any(t => t.Id == tagId))
            throw new InvalidDataException("The site still lists the removed user tag.");
        return result;
    }

    /// <summary>
    /// Updates a tag in the supplied set and reloads the set to confirm the saved options.
    /// </summary>
    public async Task<UserTagSet> UpdateUserTagAsync(
        UserTagSet set,
        int tagId,
        UserTagOptions options,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tagId);
        if (!set.Tags.Any(tag => tag.Id == tagId))
            throw new ArgumentException("The tag is missing from this set.", nameof(tagId));
        var session = set.Session ?? throw new UnauthorizedAccessException("The My Tags page did not provide API credentials.");
        options = NormalizeTagOptions(options);
        var request = new UpdateUserTagRequest(session, tagId, options);
        _ = await PostApiAsync(
            request,
            EmakiJsonSerializerContext.Default.UpdateUserTagRequest,
            EmakiJsonSerializerContext.Default.ApiResponse,
            token).ConfigureAwait(false);
        var updated = await GetUserTagSetAsync(set.Id, token).ConfigureAwait(false);
        if (!updated.Tags.Any(tag => tag.Id == tagId && tag.Options == options))
            throw new InvalidDataException("The site did not confirm the requested tag options.");
        return updated;
    }

    private static UserTagOptions NormalizeTagOptions(UserTagOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Weight is < -99 or > 99)
            throw new ArgumentOutOfRangeException(nameof(options), "Expected a tag weight from -99 through 99.");
        return options with { Color = NormalizeTagColor(options.Color) };
    }

    private static string? NormalizeTagColor(string? color)
    {
        if (string.IsNullOrEmpty(color))
            return null;
        var digits = color.StartsWith('#') ? color[1..] : color;
        if (digits.Length != 6 || !digits.All(char.IsAsciiHexDigit))
            throw new ArgumentException("Expected a six-digit RGB color such as #AABBCC.", nameof(color));
        return "#" + digits.ToUpperInvariant();
    }

    private static Uri TagSetUri(int setId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(setId);
        return RequestEncoding.Query(
            new Uri(GalleryBaseUri, "mytags"),
            new TagSetQuery(setId),
            EmakiJsonSerializerContext.Default.TagSetQuery);
    }

    private async Task<UserTagSet> PostTagSetAsync<T>(int setId, T request, JsonTypeInfo<T> typeInfo, CancellationToken token)
    {
        var uri = TagSetUri(setId);
        using var form = RequestEncoding.Form(request, typeInfo);
        using var response = await _apiClient.PostAsync(uri, form, token).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Found or HttpStatusCode.SeeOther)
            return await GetUserTagSetAsync(setId, token).ConfigureAwait(false);
        return ReadUserTagSet(await ReadSiteDocumentAsync(response, token).ConfigureAwait(false), setId);
    }

    internal UserTagSet ReadUserTagSet(HtmlDocument doc, int setId)
    {
        var selector = doc.GetElementbyId("tagset_outer") ?? throw new InvalidDataException("The My Tags selector is missing.");
        var sets = selector.SelectNodes(".//select/option")?.Select(n =>
            new UserTagSetInfo(n.GetAttributeValue("value", -1), AccountText(n))).Where(s => s.Id > 0).ToArray() ?? [];
        var selected = selector.SelectSingleNode(".//select/option[@selected]") ?? selector.SelectSingleNode(".//select/option");
        if (selected?.GetAttributeValue("value", -1) != setId)
            throw new InvalidDataException("The site did not return the requested tag set.");
        var container = doc.GetElementbyId("usertags_outer") ?? throw new InvalidDataException("The user tag list is missing.");
        var tags = new List<UserTag>();
        foreach (var row in container.ChildNodes.Where(n => n.Id?.StartsWith("usertag_", StringComparison.Ordinal) is true))
        {
            if (row.Id == "usertag_0")
                continue;
            if (!int.TryParse(row.Id.AsSpan("usertag_".Length), NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
                throw new InvalidDataException("The site returned an invalid user tag identifier.");
            var suffix = id.ToString(CultureInfo.InvariantCulture);
            var name = doc.GetElementbyId("tagpreview_" + suffix)?.GetAttributeValue("title", "");
            if (string.IsNullOrEmpty(name))
                throw new InvalidDataException("A user tag is missing its name.");
            tags.Add(new UserTag(id, HtmlEntity.DeEntitize(name), new UserTagOptions(
                IsChecked("tagwatch_" + suffix),
                IsChecked("taghide_" + suffix),
                doc.GetElementbyId("tagweight_" + suffix)?.GetAttributeValue("value", 0) ?? 0,
                Color("tagcolor_" + suffix))));
        }
        _ = long.TryParse(_cookies?.GetCookies(GalleryBaseUri)["ipb_member_id"]?.Value,
            NumberStyles.None, CultureInfo.InvariantCulture, out var memberId);
        return new UserTagSet(setId, sets, IsChecked("tagset_enable"), Color("tagcolor"), tags, GalleryApiSession.Parse(doc, memberId));

        bool IsChecked(string id) => doc.GetElementbyId(id)?.Attributes.Contains("checked") is true;

        string? Color(string id) => NormalizeTagColor(doc.GetElementbyId(id)?.GetAttributeValue("value", ""));
    }
}
