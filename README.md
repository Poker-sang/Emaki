# Emaki · 絵巻

Emaki 是面向 .NET 11 的 E-Hentai 和 ExHentai C# 客户端，名字取自日语「絵巻」（绘卷）。`EHentaiClient` 提供网站原生 API，也实现了 Misaki 的作品、按页读取、下载客户端和收藏接口。

## 站点与路由

默认站点为 EH。要使用 EX 的搜索、收藏夹和站点设置，可用现有 EX 会话创建客户端。以下示例中的 `cookies` 是含有对应站点 Cookie 的 `CookieContainer`。

```csharp
using var client = new EHentaiClient(cookies)
{
    Configuration = new EmakiConfiguration
    {
        Site = GallerySite.ExHentai
    }
};
var id = GalleryId.Parse(args[0], client.Configuration.Site);
var details = await client.GetGalleryDetailsAsync(id);
Console.WriteLine(details.Id.WebsiteUri);
```

`GalleryId.Parse` 保留完整链接的站点，第二个参数指定简写 `gid/token` 所属的站点。`PreferEHentai` 默认开启。打开 EX 画廊详情或首个缩略图索引时会先尝试 EH，收到 404、410 或站点明确的画廊不可用提示后再回 EX。设为 `false` 可直接读取 EX。直接打开的阅读页跟随链接本身。收藏、评论、投票和归档操作按目标站点发送，使用详情页返回的投票凭据时应配对使用 `details.Id`。

画廊元数据和阅读页 token 查询统一使用 `api.e-hentai.org/api.php`，返回的标识保留输入链接的来源。评分和投票使用签发凭据的站点，EX 的端点是 `exhentai.org/api.php`。排行榜、配额和 My Tags 等共享服务在 EH。

## 读取图库

添加对 `Emaki/Emaki.csproj` 的项目引用。下例接受从浏览器复制的图库 URL 或 `gid/token`，读取第一页时只请求所需的缩略图索引和阅读页。

```csharp
using Emaki;

using var client = new EHentaiClient();
var gallery = await client.GetGalleryAsync(GalleryId.Parse(args[0]));
Console.WriteLine($"{gallery.Title} ({gallery.PageCount})");

var page = await client.GetReaderPageAsync(gallery, 0);
using var stream = await client.OpenImageAsync(page.Display);
```

- 已有阅读页 URL 时，可直接调用 `GetReaderPageAsync(uri)`。显示图加载失败且 `page.ReloadKey` 有值时，`ReloadReaderPageAsync(page)` 使用网站的换源参数获取新的阅读页。`GetPageLinksAsync(gallery)` 可按顺序枚举阅读页地址。
- 构建选页网格时，`GetThumbnailsAsync(gallery)` 按需枚举每页预览，`GetThumbnailAsync(gallery, pageIndex)` 直接跳到指定页。`ImageUri` 指向独立缩略图或拼图，有 `Crop` 时按其像素坐标裁切。预览和阅读复用同一份索引缓存。
- `GetGalleriesAsync(ids)` 和 `ResolveGalleryIdsAsync(pageUris)` 对应公开 JSON API 的 `gdata` 和 `gtoken`。两者各自将请求分批，按输入顺序返回，保留重复项。`Gallery.ParentVersion`、`FirstVersion` 和 `CurrentVersion` 可用于追踪画廊更新。
- 可通过 `new EHentaiClient(cookies)` 传入按域名限定的 `CookieContainer`，或通过 `LoginAsync` 建立论坛登录会话。需要单独配置代理或传输时，向构造函数传入调用方管理的站点和媒体 `HttpClient`。网络操作均接受 `CancellationToken`。

## 搜索与收藏

`SearchAsync` 提供跨页异步枚举，`SearchPageAsync` 返回一页图库和站点提供的上下页链接。以下示例读取至少 20 页的 Non-H 画集，并在需要时翻到下一页。

```csharp
var options = new GallerySearchOptions
{
    Keyword = "artbook",
    IncludedCategories = GalleryCategories.NonH,
    MinimumPages = 20
};
var first = await client.SearchPageAsync(options);
if (first.NextPage is { } next)
{
    var second = await client.SearchPageAsync(next);
    Console.WriteLine(second.Galleries.Count);
}
```

`GalleryList` 可指定首页、热门、关注或收藏。`GallerySearchOptions` 提供标签、语言、分类、页数、最低评分、日期和游标等筛选条件。`GetRanklistAsync` 读取日榜、月榜、年榜或总榜。`LookupImageAsync` 可上传图片进行反向搜索，也可直接用阅读页的 `ImageHash` 查找含相同文件的画廊。

`GetFavoriteFoldersAsync` 返回收藏夹名称和数量。将 `List` 设为 `GalleryList.Favorites`，并指定 `FavoriteFolder`（0 到 9），即可读取其中的画廊。`GetFavoriteEntryAsync` 读取单个画廊的收藏夹和备注，`SetFavoriteEntryAsync` 支持移动和修改备注，`RemoveFavoriteEntryAsync` 移除收藏。

## 中文标签词库

`Emaki.TagTranslation` 是可单独引用的 .NET 11 类库。第一次调用 `OpenAsync` 时下载 EhTagTranslation 的纯文本词库，后续优先打开本地缓存，可离线使用。调用方提供访问公共词库的 `HttpClient` 和缓存目录。

```csharp
using Emaki.TagTranslation;

using var httpClient = new HttpClient();
var store = new TagDatabaseStore(httpClient, cacheDirectory);
var database = await store.OpenAsync();

var label = database.Find("language", "japanese")?.TranslatedName;
var suggestions = database.Suggest("日语", namespaceFilter: "language");
```

`Find` 以 EH 命名空间和原名精确查找。`Suggest` 在内存中匹配英文原名和中文译名。选中候选后，用其 `Namespace` 和 `Name` 创建 `GallerySearchTag` 即可搜索。需要使用网站提供的在线候选时，调用 Emaki 的 `EHentaiClient.SuggestTagsAsync`。

调用 `database = await store.UpdateAsync()` 主动检查上游版本。已有最新版时只检查版本标识，有新版时下载并验证后替换缓存。也可以通过 `TagDatabase.LoadAsync(stream)` 直接加载解压后的 `db.text.json`。

词库由 EhTagTranslation 贡献者维护，文本采用 CC BY-NC-SA 3.0 协议。客户端按需从其发布仓库下载。[译文数据库](https://github.com/EhTagTranslation/Database) · [数据库许可](https://github.com/EhTagTranslation/Database/blob/master/LICENSE.md) · [发布文件](https://github.com/EhTagTranslation/DatabaseReleases)

## 画廊与账户

| 功能 | 原生入口 |
|---|---|
| 画廊详情 | `GetGalleryDetailsAsync` 读取属性、标签投票状态、评论及种子和归档入口。传入 `allComments: true` 可读取全部评论。 |
| 评分、标签与评论 | `RateGalleryAsync`、`VoteTagAsync`、`VoteCommentAsync` 使用详情页返回的 `ApiSession`。评分以半星为单位，范围 1 到 10。`SuggestTagsAsync` 查询标签建议，`PostCommentAsync` 和 `EditCommentAsync` 写入评论。 |
| 种子和归档 | `GetTorrentsAsync` 返回种子链接、磁力链接和做种信息。`GetArchiveAsync` 读取归档选项、价格和准备状态。`UnlockArchiveAsync` 按站点报价提交下载请求，`GetArchiveDownloadUriAsync` 解析就绪的下载链接。`CancelArchiveAsync` 取消会话，`RequestHathDownloadAsync` 提交 H@H 下载。 |
| 访问统计 | `GetGalleryStatsAsync` 读取访问量、点击量及账户可见的排名。 |
| 我的标签 | `GetUserTagSetAsync`、`UpdateUserTagSetAsync` 管理标签集，`AddUserTagAsync`、`UpdateUserTagAsync`、`RemoveUserTagAsync` 管理关注、隐藏、权重和颜色。 |
| 账户 | `GetForumProfileAsync`、`GetSiteSettingsAsync`、`CreateSiteProfileAsync` 读取论坛资料和站点偏好、创建配置档。`GetImageQuotaAsync`、`GetAccountBalanceAsync` 和 `GetDawnEventAsync` 分别读取配额、余额和黎明事件。`ResetImageQuotaAsync` 按站点规则消耗 GP 以重置配额。 |

## 接入 Misaki

平台标识使用 Misaki 的 `IPlatformInfo.EHentai`（`"ehentai"`），也可通过 `EHentaiClient.PlatformKey` 访问。同一个客户端实现了 `IGetArtworkService`、`IDownloadHttpClientService` 和 `IPostFavoriteService`。图库实现 `IPagedArtwork` 和 `Misaki.ISerializable`。持久化使用 `Gallery.Serialize()` 和 `Gallery.Deserialize(...)`，恢复后可根据保存的图库标识和页码重新获取图片地址。

```csharp
using Emaki;
using Misaki;

using var client = new EHentaiClient();
IGetArtworkService artworkService = client;
var gallery = (IPagedArtwork) await artworkService.GetArtworkAsync(args[0]);
var page = await artworkService.GetPageAsync(gallery, 0);
if (page.Display is FileSource display)
    Console.WriteLine(display.Uri);
```

页码从 0 开始。`ArtworkPage.Display` 是站点为本次阅读提供的图片。`ArtworkPage.Original` 默认为 `null`。将 `client.Configuration.UseOriginalImages` 设为 `true` 后，再次解析页面时才会返回站点提供的独立原图下载地址。该页没有独立原图链接时，`Original` 也为 `null`。调用方可用 `page.Original ?? page.Display` 选择下载源。EH 账号若已启用原图浏览，站点提供的显示图本身也可能是原图。

`ArtworkPage.Previews` 依次包含可用的目录缩略图和显示图。读取列表只解析地址和尺寸。独立缩略图使用 `FileSource`，拼图缩略图使用 Misaki 2.1 的 `SpriteRegionSource`，绘制时按其 `Region` 从 `Uri` 指向的拼图裁切。只展示选页目录时，用 `GetThumbnailsAsync` 即可省去阅读页请求。

原生 `GetReaderPageAsync` 始终报告站点实际提供的 `ReaderPage.Original`。它的 `FileName` 取自下载名称或上传文件名，缺失时为 `null`。GIF、WebP 和 APNG 都可能包含多帧，显示图和原图也可能采用不同的文件格式。

首次跳到后面的图片时，客户端通过第一个缩略图索引确定每个索引覆盖的页数，再直接请求目标索引和单个阅读页。在同一客户端中复用图库对象可以复用已加载的索引。上游 `gdata` 不提供当前用户的收藏状态，也不提供浏览量和收藏数，Misaki 映射中的对应值分别为 `false`、`-1` 和 `-1`。

有登录会话时，可以用 `GetFavoriteAsync(galleryId)` 查询实际收藏状态，或调用 `PostFavoriteAsync(galleryId.ToString(), favorite)` 添加或移除收藏。后者返回站点确认的最终状态。对已收藏图库重复添加会保留原收藏夹和备注。

## 构建与测试

默认构建为 CoreCLR 和 Native AOT 启用 Runtime Async。面向 Mono 的应用可以从源码构建，并传入 `-p:EnableRuntimeAsync=false` 使用编译器生成的异步状态机。

```shell
dotnet build Emaki.slnx -c Release
dotnet test --solution Emaki.slnx -c Release
```

测试通过本地 HTTP 替身覆盖 JSON 请求和 HTML 解析。客户端与模型参考 Mako 和 Imouto 的 Misaki 接入方式，网站端点和页面结构参考 JHenTai 与 EHWiki。[Misaki](https://github.com/Pixeval/Misaki) · [Mako](https://github.com/Pixeval/Mako) · [Imouto](https://github.com/Pixeval/Imouto) · [JHenTai](https://github.com/jiangtian616/JHenTai/tree/f6996bb9ef6f18a695c512b58f9d94c757d5ec52) · [E-Hentai API](https://ehwiki.org/wiki/API)
