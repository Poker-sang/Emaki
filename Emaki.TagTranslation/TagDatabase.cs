using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Emaki.TagTranslation;

/// <summary>
/// A read-only snapshot of the E-Hentai tag translations from EhTagTranslation.
/// </summary>
public sealed class TagDatabase
{
    private readonly FrozenDictionary<string, FrozenDictionary<string, TranslatedTag>> _namespaces;

    internal string Revision { get; }

    private TagDatabase(
        string revision,
        FrozenDictionary<string, FrozenDictionary<string, TranslatedTag>> namespaces)
    {
        Revision = revision;
        _namespaces = namespaces;
    }

    /// <summary>
    /// Loads an uncompressed <c>db.text.json</c> stream and leaves it open.
    /// </summary>
    public static async Task<TagDatabase> LoadAsync(
        Stream stream,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        token.ThrowIfCancellationRequested();

        TagDatabaseDocument? document;
        try
        {
            document = await JsonSerializer.DeserializeAsync(
                stream,
                TagDatabaseJsonContext.Default.TagDatabaseDocument,
                token).ConfigureAwait(false);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("Invalid EhTagTranslation JSON.", exception);
        }

        if (document?.Version is not 7)
            throw new InvalidDataException("Expected version 7 of the EhTagTranslation database format.");
        var revision = document.Head?.Sha;
        if (!IsValidRevision(revision))
            throw new InvalidDataException("The tag database is missing a valid commit SHA.");
        if (document.Data is null)
            throw new InvalidDataException("The tag database is missing its namespace list.");

        var namespaces = new Dictionary<string, FrozenDictionary<string, TranslatedTag>>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in document.Data)
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(group?.Namespace) || group.Data is null)
                throw new InvalidDataException("A tag namespace is missing its name or data.");

            // The rows table describes the namespaces themselves.
            if (group.Namespace is "rows")
                continue;

            var tags = new Dictionary<string, TranslatedTag>(group.Data.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var (name, translation) in group.Data)
            {
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(translation?.Name))
                    throw new InvalidDataException($"A tag in '{group.Namespace}' is missing its name or translation.");
                if (!tags.TryAdd(name, new TranslatedTag(group.Namespace, name, translation.Name)))
                    throw new InvalidDataException($"Duplicate tag '{group.Namespace}:{name}'.");
            }

            if (!namespaces.TryAdd(group.Namespace, tags.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase)))
                throw new InvalidDataException($"Duplicate tag namespace '{group.Namespace}'.");
        }

        if (!namespaces.Values.Any(tags => tags.Count > 0))
            throw new InvalidDataException("The tag database contains no searchable tags.");
        return new TagDatabase(revision, namespaces.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Looks up a tag by its canonical namespace and name, ignoring case.
    /// Returns <see langword="null" /> when the tag is absent.
    /// </summary>
    public TranslatedTag? Find(string namespaceName, string name)
    {
        ArgumentNullException.ThrowIfNull(namespaceName);
        ArgumentNullException.ThrowIfNull(name);
        return _namespaces.TryGetValue(namespaceName, out var tags)
            ? tags.GetValueOrDefault(name)
            : null;
    }

    /// <summary>
    /// Finds tags by their canonical or translated names, optionally within one namespace.
    /// Exact matches precede prefixes and then substrings. Ties are ordered by canonical name and namespace.
    /// </summary>
    public IReadOnlyList<TranslatedTag> Suggest(
        string text,
        string? namespaceFilter = null,
        int limit = 20)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        var query = text.Trim();
        if (limit is 0 || query.Length is 0)
            return [];

        IEnumerable<TranslatedTag> candidates;
        if (namespaceFilter is null)
            candidates = _namespaces.Values.SelectMany(group => group.Values);
        else if (_namespaces.TryGetValue(namespaceFilter, out var group))
            candidates = group.Values;
        else
            return [];

        return candidates.Select(tag => (
                Tag: tag,
                Rank: Math.Min(GetRank(tag.Name, query), GetRank(tag.TranslatedName, query))))
            .Where(match => match.Rank < 3)
            .OrderBy(match => match.Rank)
            .ThenBy(match => match.Tag.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(match => match.Tag.Namespace, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .Select(match => match.Tag)
            .ToArray();
    }

    internal static bool IsValidRevision([NotNullWhen(true)] string? revision) =>
        revision is { Length: 40 } && revision.All(char.IsAsciiHexDigit);

    private static int GetRank(string name, string query) =>
        name.IndexOf(query, StringComparison.OrdinalIgnoreCase) switch
        {
            0 when name.Length == query.Length => 0,
            0 => 1,
            > 0 => 2,
            _ => 3
        };
}
