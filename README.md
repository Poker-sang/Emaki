# Emaki · 絵巻

Emaki 是面向 .NET 11 的 E-Hentai 公开站客户端。名字取自日语「絵巻」（绘卷）。项目提供强类型的 C# API，并实现 Misaki 的图库、单图和下载客户端接口。

## 读取图库

添加对 `Emaki/Emaki.csproj` 的项目引用。下例接受从浏览器复制的图库 URL 或 `gid/token`，读取第一页时只请求所需的缩略图索引和阅读页。

```csharp
using Emaki;

using var client = new EHentaiClient();
var gallery = await client.GetGalleryAsync(GalleryId.Parse(args[0]));
Console.WriteLine($"{gallery.Title} ({gallery.PageCount})");

await foreach (var link in client.GetPageLinksAsync(gallery))
{
    var page = await client.GetPageAsync(gallery, link);
    using var stream = await client.GetImageDownloadClient().GetStreamAsync(page.ImageUri);
    // 在这里读取图片流。page.OriginalImage 包含站点为当前会话提供的原图信息。
    break;
}
```

- `SearchAsync(keyword)` 按网站顺序异步枚举图库，支持标签表达式，按需跟随下一页游标。
- `GetGalleriesAsync(ids)` 通过 `gdata` 分批读取元数据，每批最多 25 本，返回顺序与传入的 ID 一致。
- `ResolveGalleryIdAsync(pageUri)` 通过 `gtoken` 将形如 `/s/{key}/{gid}-{page}` 的阅读页地址转换为图库标识。
- 以上异步接口均接受 `CancellationToken`。可以向构造函数传入调用方管理的两个 `HttpClient`，分别配置站点与 API 请求、图片下载所需的代理或会话；使用会话时请将 Cookie 限定在对应域名下。

## 接入 Misaki

`EHentaiClient.PlatformKey` 为 `ehentai`。同一个客户端实现了 `IGetArtworkService`、`IDownloadHttpClientService` 和 `IPostFavoriteService`。图库实现 `IImageSet` 和 `Misaki.ISerializable`，页图实现 `ISingleImage`。持久化使用 `Gallery.Serialize()` 和 `Gallery.Deserialize(...)`，恢复后可重新解析当前可用的图片地址。

```csharp
using Emaki;
using Misaki;

using var client = new EHentaiClient();
var gallery = (IImageSet) await ((IGetArtworkService) client).GetArtworkAsync(args[0]);
await gallery.Pages.PreloadListAsync(client);
var firstImage = gallery.Pages[0].ImageUri;
```

`PreloadListAsync` 会解析整本图库的阅读页，消耗站点的图片浏览配额。阅读器可以用 `GetPageLinksAsync` 和 `GetPageAsync` 逐页解析。上游 `gdata` 不提供当前用户的收藏状态，也不提供浏览量和收藏数，Misaki 映射中的对应值分别为 `false`、`-1` 和 `-1`。

有登录会话时，可以用 `GetFavoriteAsync(galleryId)` 查询实际收藏状态，或调用 `PostFavoriteAsync(galleryId.ToString(), favorite)` 添加或移除收藏。后者返回站点确认的最终状态。对已收藏图库重复添加会保留原收藏夹和备注。

## 构建与测试

默认构建为 CoreCLR 和 Native AOT 启用 Runtime Async。面向 Mono 的应用可以从源码构建，并传入 `-p:EnableRuntimeAsync=false` 使用编译器生成的异步状态机。

```shell
dotnet build Emaki.slnx -c Release
dotnet test --solution Emaki.slnx -c Release
```

测试通过本地 HTTP 替身覆盖 JSON 请求和 HTML 解析。客户端与模型参考 Mako 和 Imouto 的 Misaki 接入方式，网站端点和页面结构参考 JHenTai 与 EHWiki。[Misaki](https://github.com/Pixeval/Misaki) · [Mako](https://github.com/Pixeval/Mako) · [Imouto](https://github.com/Pixeval/Imouto) · [JHenTai](https://github.com/jiangtian616/JHenTai/tree/f6996bb9ef6f18a695c512b58f9d94c757d5ec52) · [E-Hentai API](https://ehwiki.org/wiki/API)
