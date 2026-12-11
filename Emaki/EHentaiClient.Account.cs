using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Emaki.Net;
using Emaki.Net.Requests;
using HtmlAgilityPack;

namespace Emaki;

public sealed partial class EHentaiClient
{
    private static readonly Uri _Forums = new("https://forums.e-hentai.org/index.php");
    private Uri SettingsUri => new(GallerySites.BaseUri(Site), "uconfig.php");
    private static readonly Uri _AccountHome = new("https://e-hentai.org/home.php");

    /// <summary>
    /// Creates a client signed in through the forums. Its session cookies live in memory.
    /// </summary>
    public static async Task<EHentaiClient> LoginAsync(string userName, string password, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        ArgumentException.ThrowIfNullOrEmpty(password);
        var cookies = new CookieContainer();
        using var http = new HttpClient(new HttpClientHandler
        {
            CookieContainer = cookies,
            AllowAutoRedirect = false
        });
        await SignInAsync(http, cookies, userName, password, token).ConfigureAwait(false);
        return new EHentaiClient(cookies);
    }

    internal static async Task SignInAsync(
        HttpClient http,
        CookieContainer cookies,
        string userName,
        string password,
        CancellationToken token)
    {
        var request = new ForumLoginRequest(_Forums.AbsoluteUri + "?", userName, password);
        using var form = RequestEncoding.Form(request, EmakiJsonSerializerContext.Default.ForumLoginRequest);
        var uri = RequestEncoding.Query(
            _Forums,
            new ForumLoginQuery("Login", "01"),
            EmakiJsonSerializerContext.Default.ForumLoginQuery);
        using var response = await http.PostAsync(uri, form, token).ConfigureAwait(false);
        if (response.StatusCode is not HttpStatusCode.Found and not HttpStatusCode.SeeOther)
            _ = response.EnsureSuccessStatusCode();
        var session = cookies.GetCookies(GalleryBaseUri);
        if (!long.TryParse(session["ipb_member_id"]?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var memberId) || memberId <= 0
            || string.IsNullOrEmpty(session["ipb_pass_hash"]?.Value))
            throw new UnauthorizedAccessException("The forums did not issue an authenticated gallery session.");
    }

    public async Task<ForumProfile> GetForumProfileAsync(long memberId, CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(memberId);
        var uri = RequestEncoding.Query(
            _Forums,
            new ForumMemberQuery(memberId),
            EmakiJsonSerializerContext.Default.ForumMemberQuery);
        var doc = await GetDocumentAsync(uri, token).ConfigureAwait(false);
        var profile = doc.GetElementbyId("profilename") ?? throw new InvalidDataException("The forum profile is missing.");
        var user = doc.DocumentNode.SelectSingleNode("//*[contains(concat(' ',normalize-space(@class),' '),' home ')]/b/a");
        var avatar = profile.SelectSingleNode("following-sibling::*[2]//img")?.GetAttributeValue("src", "");
        return new ForumProfile(memberId, AccountText(profile), user is null ? null : AccountText(user),
            !string.IsNullOrWhiteSpace(avatar) && Uri.TryCreate(_Forums, avatar, out var address)
                && address.Scheme is "http" or "https" ? address : null);
    }

    public async Task<SiteSettings> GetSiteSettingsAsync(CancellationToken token = default) =>
        ReadSettings(await GetDocumentAsync(SettingsUri, token).ConfigureAwait(false));

    public async Task<SiteSettings> CreateSiteProfileAsync(string name, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var uri = SettingsUri;
        var existing = ReadSettings(await GetDocumentAsync(uri, token).ConfigureAwait(false));
        var profile = existing.Profiles.FirstOrDefault(p => p.IsSelected) ?? existing.Profiles.First();
        var request = new CreateSiteProfileRequest(name, profile.Id);
        var document = await PostSiteFormAsync(uri, request, EmakiJsonSerializerContext.Default.CreateSiteProfileRequest, token)
            .ConfigureAwait(false);
        var result = ReadSettings(document);
        if (!result.Profiles.Any(p => p.Name == name && existing.Profiles.All(old => old.Id != p.Id)))
            throw new InvalidDataException("The site did not confirm the new profile.");
        return result;
    }

    private static SiteSettings ReadSettings(HtmlDocument doc)
    {
        var options = doc.GetElementbyId("profile_form")?.Descendants("option")
            ?? throw new InvalidDataException("The site settings form is missing.");
        var profiles = options.Select(n => new SiteProfile(n.GetAttributeValue("value", -1), AccountText(n),
            n.Attributes.Contains("selected"))).Where(p => p.Id >= 0).ToArray();
        if (profiles.Length is 0)
            throw new InvalidDataException("The site settings contain no profiles.");
        var labels = doc.DocumentNode.SelectNodes("//label[input[@checked]]")?.Select(AccountText) ?? [];
        var layout = labels.FirstOrDefault(s => s is "Minimal" or "Minimal+" or "Compact" or "Extended" or "Thumbnail");
        var rows = CheckedLabel("trsel");
        return new SiteSettings(profiles, doc.GetElementbyId("tl_1")?.Attributes.Contains("checked") is true,
            layout, CheckedLabel("tssel"), int.TryParse(rows, out var count) ? count : null);

        string? CheckedLabel(string id) =>
            doc.GetElementbyId(id)?.SelectSingleNode(".//label[input[@checked]]") is { } n ? AccountText(n) : null;
    }

    public async Task<ImageQuota> GetImageQuotaAsync(CancellationToken token = default) =>
        ReadQuota(await GetDocumentAsync(_AccountHome, token).ConfigureAwait(false));

    /// <summary>
    /// Spends the GP required by the site to reset this account's image quota.
    /// </summary>
    public async Task<ImageQuota> ResetImageQuotaAsync(CancellationToken token = default)
    {
        var doc = await PostSiteFormAsync(_AccountHome, new ResetImageQuotaRequest(),
            EmakiJsonSerializerContext.Default.ResetImageQuotaRequest, token).ConfigureAwait(false);
        return ReadQuota(doc);
    }

    private static ImageQuota ReadQuota(HtmlDocument doc)
    {
        var boxes = doc.DocumentNode.Descendants().Where(n => n.HasClass("homebox")).ToArray();
        if (boxes.Length is 0)
            throw new InvalidDataException("The account home page is missing.");
        const string resetControl = ".//form//input[@value='Reset Quota' or @name='reset_imagelimit']";
        var box = boxes.FirstOrDefault(node => node.SelectSingleNode(resetControl) is not null);
        if (box is null)
            return new ImageQuota(null, null, null, false);

        var paragraphs = box.Elements("p").ToArray();
        var usage = paragraphs.FirstOrDefault()?.Elements("strong").ToArray() ?? [];
        if (usage.Length < 2)
            throw new InvalidDataException("The account home page is missing the image usage or limit.");
        var canReset = !box.SelectSingleNode(resetControl)!.Attributes.Contains("disabled");
        return new ImageQuota(
            ReadNumber(usage[0]),
            ReadNumber(usage[^1]),
            ReadNumber(paragraphs.ElementAtOrDefault(1)?.Element("strong")),
            canReset);

        static long ReadNumber(HtmlNode? element) =>
            element is not null && long.TryParse(AccountText(element), NumberStyles.AllowThousands,
                CultureInfo.InvariantCulture, out var value)
                ? value
                : throw new InvalidDataException("The account home page returned an invalid image quota.");
    }

    /// <summary>
    /// Gets the balances displayed on the GP exchange and Hath Perks pages.
    /// </summary>
    public async Task<AccountBalance> GetAccountBalanceAsync(CancellationToken token = default)
    {
        var exchangeUri = RequestEncoding.Query(
            new Uri(GalleryBaseUri, "exchange.php"),
            new ExchangeQuery("gp"),
            EmakiJsonSerializerContext.Default.ExchangeQuery);
        var exchange = await GetDocumentAsync(exchangeUri, token).ConfigureAwait(false);
        var hath = await GetDocumentAsync(new Uri(GalleryBaseUri, "hathperks.php"), token).ConfigureAwait(false);
        var buy = exchange.GetElementbyId("buyform") ?? throw new InvalidDataException("The GP exchange page is missing.");
        var sell = exchange.GetElementbyId("sellform") ?? throw new InvalidDataException("The GP exchange page is missing.");
        return new AccountBalance(Balance(buy, "Credits"), Balance(sell, "GP"),
            ParseSiteAmount(HathBalancePattern.Match(AccountText(hath.DocumentNode)).Groups[1].Value));

        static decimal? Balance(HtmlNode form, string unit)
        {
            var info = form.ParentNode?.SelectSingleNode("following-sibling::*[1]");
            var match = BalancePattern.Matches(info is null ? "" : AccountText(info))
                .FirstOrDefault(m => m.Groups[2].Value.Equals(unit, StringComparison.OrdinalIgnoreCase));
            return match is null ? null : ParseSiteAmount(match.Groups[1].Value);
        }
    }

    /// <summary>
    /// Returns the Dawn event when the news page displays one.
    /// </summary>
    public async Task<DawnEvent?> GetDawnEventAsync(CancellationToken token = default)
    {
        var doc = await GetDocumentAsync(new Uri(GalleryBaseUri, "news.php"), token).ConfigureAwait(false);
        if (doc.GetElementbyId("eventpane") is not { } pane)
            return null;
        var message = pane.SelectSingleNode("div/p[2]") ?? pane;
        var href = pane.SelectSingleNode(".//a")?.GetAttributeValue("href", "");
        return new DawnEvent(AccountText(message),
            !string.IsNullOrEmpty(href) && Uri.TryCreate(GalleryBaseUri, HtmlEntity.DeEntitize(href), out var uri)
            && uri.Scheme is "http" or "https" ? uri : null);
    }

    private static string AccountText(HtmlNode node) => HtmlEntity.DeEntitize(node.InnerText).Replace('\u00a0', ' ').Trim();

    private static decimal? ParseSiteAmount(string value)
    {
        var number = value.Trim();
        var scale = char.ToUpperInvariant(number.LastOrDefault()) switch
        {
            'K' => 1000,
            'M' => 1000000,
            _ => 1
        };
        if (scale > 1)
            number = number[..^1];
        return decimal.TryParse(number, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) ? amount * scale : null;
    }

    [GeneratedRegex(@"([\d,.]+[kKmM]?)\s*(Credits|GP)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BalancePattern { get; }

    [GeneratedRegex(@"You currently have\s+([\d,.]+)\s+Hath", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HathBalancePattern { get; }
}
