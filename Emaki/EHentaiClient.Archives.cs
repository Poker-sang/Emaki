using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Emaki.Net;
using Emaki.Net.Requests;
using HtmlAgilityPack;

namespace Emaki;

public sealed partial class EHentaiClient
{
    public async Task<IReadOnlyList<GalleryTorrentListing>> GetTorrentsAsync(GalleryId id, CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(id.Gid);
        var uri = RequestEncoding.Query(
            new Uri(GallerySites.BaseUri(id.Site), "gallerytorrents.php"),
            new GalleryQuery(id.Gid, id.Token),
            EmakiJsonSerializerContext.Default.GalleryQuery);
        var document = await GetDocumentAsync(uri, token).ConfigureAwait(false);
        var list = document.GetElementbyId("torrentinfo") ?? throw new InvalidDataException("Missing gallery torrent list.");
        var result = new List<GalleryTorrentListing>();
        foreach (var form in list.Descendants("form"))
        {
            var anchor = form.Descendants("a").FirstOrDefault(a => TorrentHash.IsMatch(a.GetAttributeValue("href", "")));
            if (anchor is null)
                continue;
            var download = ReadMediaUri(uri, anchor, "href");
            if (download is null || download.UserInfo.Length > 0 || !download.IsDefaultPort ||
                !(GallerySites.TryGetSite(download, out _) || download.IdnHost is "ehtracker.org" or "www.ehtracker.org"))
                throw new InvalidDataException("Invalid gallery torrent link.");
            var hash = TorrentHash.Match(download.AbsolutePath).Groups[1].Value;
            var cells = form.Descendants("td").ToArray();
            string? Field(string label)
            {
                var cell = cells.Select(SiteText).FirstOrDefault(text => text?.StartsWith(label + ":", StringComparison.OrdinalIgnoreCase) is true);
                return cell?[(label.Length + 1)..].Trim();
            }
            var posted = Field("Posted");
            var dateLabel = cells.SelectMany(c => c.Descendants("span")).FirstOrDefault(s => SiteText(s) == posted);
            var outdated = dateLabel?.GetAttributeValue("style", "").Replace(" ", "")
                .Contains("color:red", StringComparison.OrdinalIgnoreCase) is true;
            result.Add(new GalleryTorrentListing(
                SiteText(anchor) ?? "",
                download,
                new Uri($"magnet:?xt=urn:btih:{hash}"),
                posted,
                Field("Size"),
                Field("Uploader"),
                ParseSiteNumber(Field("Seeds")),
                ParseSiteNumber(Field("Peers")),
                ParseSiteNumber(Field("Downloads")),
                outdated));
        }
        return result;
    }

    /// <summary>
    /// Reads the archive options or the current preparation state from the gallery's Archive Download popup.
    /// </summary>
    public async Task<GalleryArchive> GetArchiveAsync(Uri archiveUri, CancellationToken token = default)
    {
        RequireArchiver(archiveUri);
        return ParseArchive(archiveUri, await GetDocumentAsync(archiveUri, token).ConfigureAwait(false));
    }

    /// <summary>
    /// Accepts the site's quoted archive charge. A preparing response can be checked again with the same format.
    /// </summary>
    public async Task<GalleryArchive> UnlockArchiveAsync(
        Uri archiveUri,
        GalleryArchiveFormat format,
        CancellationToken token = default)
    {
        RequireArchiver(archiveUri);
        var request = new UnlockArchiveRequest(format);
        var result = await PostSiteFormAsync(archiveUri, request, EmakiJsonSerializerContext.Default.UnlockArchiveRequest, token)
            .ConfigureAwait(false);
        return ParseArchive(archiveUri, result);
    }

    public async Task<GalleryArchive> CancelArchiveAsync(Uri archiveUri, CancellationToken token = default)
    {
        RequireArchiver(archiveUri);
        var response = await PostSiteFormAsync(archiveUri, new CancelArchiveRequest(),
            EmakiJsonSerializerContext.Default.CancelArchiveRequest, token).ConfigureAwait(false);
        ThrowOnArchiveError(response);
        return await GetArchiveAsync(archiveUri, token).ConfigureAwait(false);
    }

    /// <summary>
    /// Requests the selected H@H archive and returns the status message shown by the site.
    /// </summary>
    public async Task<string> RequestHathDownloadAsync(
        Uri archiveUri,
        string resolution,
        CancellationToken token = default)
    {
        RequireArchiver(archiveUri);
        ArgumentException.ThrowIfNullOrWhiteSpace(resolution);
        var request = new HathDownloadRequest(resolution);
        var response = await PostSiteFormAsync(archiveUri, request, EmakiJsonSerializerContext.Default.HathDownloadRequest, token)
            .ConfigureAwait(false);
        ThrowOnArchiveError(response);
        return SiteText(response.GetElementbyId("db")?.Elements("p").FirstOrDefault())
            ?? throw new InvalidDataException("Missing H@H request status.");
    }

    /// <summary>
    /// Resolves the ready archive's continuation page to a direct file download.
    /// </summary>
    public async Task<Uri> GetArchiveDownloadUriAsync(Uri continueUri, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(continueUri);
        if (!IsArchiveDownloadHost(continueUri))
            throw new ArgumentException("Expected an E-Hentai archive continuation URL.", nameof(continueUri));
        // H@H archive hosts serve signed links and do not require the gallery account's credentials.
        var http = GallerySites.TryGetSite(continueUri, out _) ? _apiClient : _imageClient;
        var document = new HtmlDocument();
        document.LoadHtml(await http.GetStringAsync(continueUri, token).ConfigureAwait(false));
        ThrowOnArchiveError(document);
        var anchor = document.GetElementbyId("db")?.SelectSingleNode("./p/a[@href]");
        if (anchor is null || ReadMediaUri(continueUri, anchor, "href") is not { } link || !IsArchiveDownloadHost(link))
            throw new InvalidDataException("Missing or invalid archive download link.");
        // The archive server signs its own parameters. Preserve their order, escaping and duplicates.
        var fields = link.Query.Length > 1 ? link.Query[1..].Split('&').ToList() : [];
        fields.RemoveAll(field => IsParameter(field, "autostart"));
        if (!fields.Any(field => IsParameter(field, "start")))
            fields.Add("start=1");
        return new UriBuilder(link) { Query = string.Join('&', fields) }.Uri;

        static bool IsParameter(string field, string name) =>
            field.Equals(name, StringComparison.OrdinalIgnoreCase) || field.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase);
    }

    private static void RequireArchiver(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!GallerySites.TryGetSite(uri, out _) || uri.Scheme != "https" || uri.AbsolutePath != "/archiver.php")
            throw new ArgumentException("Expected a secure E-Hentai archiver.php URL.", nameof(uri));
    }

    private static bool IsArchiveDownloadHost(Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme is not ("https" or "http") || uri.UserInfo.Length != 0)
            return false;
        if (uri.IdnHost.EndsWith(".hath.network", StringComparison.Ordinal))
            return true;
        return uri.Scheme == "https" && uri.IsDefaultPort
            && (GallerySites.TryGetSite(uri, out _) || uri.IdnHost.EndsWith(".e-hentai.org", StringComparison.Ordinal)
                || uri.IdnHost.EndsWith(".exhentai.org", StringComparison.Ordinal));
    }

    private static GalleryArchive ParseArchive(Uri uri, HtmlDocument document)
    {
        ThrowOnArchiveError(document);
        var box = document.GetElementbyId("db");
        var continuation = document.GetElementbyId("continue");
        Uri? link = null;
        if (continuation?.Descendants("a").FirstOrDefault() is { } anchor)
        {
            link = ReadMediaUri(uri, anchor, "href");
            if (link is null || !IsArchiveDownloadHost(link))
                throw new InvalidDataException("Invalid archive continuation link.");
        }
        var options = new List<GalleryArchiveOption>();
        foreach (var form in box?.Descendants("form") ?? [])
        {
            var inputs = form.Descendants("input").ToArray();
            var code = inputs.FirstOrDefault(i => i.GetAttributeValue("name", "") is "dltype")?.GetAttributeValue("value", "");
            if (code is not ("org" or "res"))
                continue;
            var button = inputs.FirstOrDefault(i => i.GetAttributeValue("name", "") is "dlcheck")
                ?? inputs.FirstOrDefault(i => i.GetAttributeValue("type", "") is "submit");
            var panel = form.ParentNode;
            options.Add(new GalleryArchiveOption(
                code is "org" ? GalleryArchiveFormat.Original : GalleryArchiveFormat.Resampled,
                SiteText(panel?.SelectSingleNode("./p/strong")),
                SiteText(panel?.SelectSingleNode("./div/strong")),
                HtmlEntity.DeEntitize(button?.GetAttributeValue("value", "") ?? ""),
                button is not null && !button.Attributes.Contains("disabled")));
        }
        var hath = new List<HathArchiveOption>();
        foreach (var cell in box?.Descendants("td") ?? [])
        {
            var lines = cell.Elements("p").ToArray();
            if (lines.Length < 5 || SiteText(lines[0]) is not { } description)
                continue;
            var onclick = lines[0].Descendants("a").FirstOrDefault()?.GetAttributeValue("onclick", "");
            var match = onclick is null ? null : HathResolution.Match(onclick);
            hath.Add(new HathArchiveOption(
                description,
                match?.Success is true ? match.Groups[1].Value : null,
                SiteText(lines[2]),
                SiteText(lines[4])));
        }
        var wallet = box?.Elements("p").Select(SiteText).FirstOrDefault(s => s?.Contains(" GP", StringComparison.OrdinalIgnoreCase) is true
            || s?.Contains(" Credits", StringComparison.OrdinalIgnoreCase) is true);
        long? Balance(string unit)
        {
            var match = ArchiveBalance.Matches(wallet ?? "")
                .FirstOrDefault(m => m.Groups[2].Value.Equals(unit, StringComparison.OrdinalIgnoreCase));
            return long.TryParse(match?.Groups[1].Value, NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var value)
                ? value : null;
        }

        var status = GalleryArchiveStatus.Offers;
        if (link is not null)
            status = GalleryArchiveStatus.Ready;
        else if (continuation is not null || IsArchivePreparing(document))
            status = GalleryArchiveStatus.Preparing;
        else if (options.Count == 0 && hath.Count == 0)
            throw new InvalidDataException("The response did not contain archive options or a preparation status.");
        return new GalleryArchive(
            uri,
            status,
            Balance("GP"),
            Balance("Credits"),
            options,
            hath,
            link);
    }

    private static bool IsArchivePreparing(HtmlDocument document)
    {
        var status = SiteText(document.DocumentNode) ?? "";
        return status.Contains("preparing", StringComparison.OrdinalIgnoreCase)
            || status.Contains("being prepared", StringComparison.OrdinalIgnoreCase)
            || status.Contains("please wait", StringComparison.OrdinalIgnoreCase);
    }

    private static void ThrowOnArchiveError(HtmlDocument document)
    {
        var message = SiteText(document.DocumentNode) ?? "";
        if (document.DocumentNode.SelectSingleNode("//input[@type='password']") is not null)
            throw new UnauthorizedAccessException("An authenticated E-Hentai session is required.");
        if (message.Contains("You do not have enough funds", StringComparison.OrdinalIgnoreCase)
            || message.Contains("archive session has been used from too many", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(message);
    }

    [GeneratedRegex(@"(?:^|/)([a-fA-F0-9]{40})\.torrent(?:$|[?#])")]
    private static partial Regex TorrentHash { get; }

    [GeneratedRegex("""\(\s*['"](\w+)['"]\s*\)""")]
    private static partial Regex HathResolution { get; }

    [GeneratedRegex(@"([\d,]+)\s+(GP|Credits)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ArchiveBalance { get; }
}
