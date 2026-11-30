# Emaki · 絵巻

Emaki 是面向 .NET 11 的 E-Hentai 公开站客户端。名字取自日语「絵巻」（绘卷）。项目提供强类型的 C# API，并实现 Misaki 2.0 的作品、按页读取和下载客户端接口。

## 读取图库

添加对 `Emaki/Emaki.csproj` 的项目引用。下例接受从浏览器复制的图库 URL 或 `gid/token`，读取第一页时只请求所需的缩略图索引和阅读页。

```csharp
using Emaki;
using Misaki;

using var client = new EHentaiClient();
var gallery = await client.GetGalleryAsync(GalleryId.Parse(args[0]));
Console.WriteLine($"{gallery.Title} ({gallery.PageCount})");

var page = await client.GetPageAsync(gallery, 0);
var display = (FileSource) page.Display;
using var stream = await client.GetImageDownloadClient().GetStreamAsync(display.Uri);
// 在这里读取图片流。page.Original 包含站点为当前会话提供的原图信息。
```

- `SearchAsync(keyword)` 按网站顺序异步枚举图库，支持标签表达式，按需跟随下一页游标。
- `GetGalleriesAsync(ids)` 通过 `gdata` 分批读取元数据，每批最多 25 本，返回顺序与传入的 ID 一致。
- `GetPageLinksAsync(gallery)` 按顺序枚举阅读页链接，按需加载索引。持有阅读页地址时可直接调用 `GetPageAsync(gallery, uri)`。
- `ResolveGalleryIdAsync(pageUri)` 通过 `gtoken` 将形如 `/s/{key}/{gid}-{page}` 的阅读页地址转换为图库标识。
- 以上异步接口均接受 `CancellationToken`。可以向构造函数传入调用方管理的两个 `HttpClient`，分别配置站点与 API 请求、图片下载所需的代理或会话；使用会话时请将 Cookie 限定在对应域名下。

## 接入 Misaki

平台标识使用 Misaki 2.0.1 的 `IPlatformInfo.EHentai`（`"ehentai"`），也可通过 `EHentaiClient.PlatformKey` 访问。同一个客户端实现了 `IGetArtworkService`、`IDownloadHttpClientService` 和 `IPostFavoriteService`。图库实现 `IPagedArtwork` 和 `Misaki.ISerializable`。持久化使用 `Gallery.Serialize()` 和 `Gallery.Deserialize(...)`，恢复后可根据保存的图库标识和页码重新获取图片地址。

```csharp
using Emaki;
using Misaki;

using var client = new EHentaiClient();
IGetArtworkService artworkService = client;
var gallery = (IPagedArtwork) await artworkService.GetArtworkAsync(args[0]);
var page = await artworkService.GetPageAsync(gallery, 0);
if (page.Original is FileSource original)
    Console.WriteLine(original.FileName ?? original.Uri.ToString());
```

页码从 0 开始。`ArtworkPage.Display` 是站点提供的显示图，`Original` 在当前会话允许下载原图时提供。Emaki 将它们映射为 `FileSource`。GIF、WebP 和 APNG 都可以包含多帧。显示图可能是静态 WebP，而同一页的原图是扩展名为 `.png` 的 APNG，调用方可通过解码确定实际帧数。原图的 `FileName` 取自站点的下载名称或上传文件名，站点没有提供时为 `null`。同一页的显示图可能已被转换为 WebP，拥有独立的文件名。

首次跳到后面的图片时，客户端通过第一个缩略图索引确定每个索引覆盖的页数，再直接请求目标索引和单个阅读页。在同一客户端中复用图库对象可以复用已加载的索引。上游 `gdata` 不提供当前用户的收藏状态，也不提供浏览量和收藏数，Misaki 映射中的对应值分别为 `false`、`-1` 和 `-1`。

有登录会话时，可以用 `GetFavoriteAsync(galleryId)` 查询实际收藏状态，或调用 `PostFavoriteAsync(galleryId.ToString(), favorite)` 添加或移除收藏。后者返回站点确认的最终状态。对已收藏图库重复添加会保留原收藏夹和备注。

## 构建与测试

默认构建为 CoreCLR 和 Native AOT 启用 Runtime Async。面向 Mono 的应用可以从源码构建，并传入 `-p:EnableRuntimeAsync=false` 使用编译器生成的异步状态机。

```shell
dotnet build Emaki.slnx -c Release
dotnet test --solution Emaki.slnx -c Release
```

测试通过本地 HTTP 替身覆盖 JSON 请求和 HTML 解析。客户端与模型参考 Mako 和 Imouto 的 Misaki 接入方式，网站端点和页面结构参考 JHenTai 与 EHWiki。[Misaki](https://github.com/Pixeval/Misaki) · [Mako](https://github.com/Pixeval/Mako) · [Imouto](https://github.com/Pixeval/Imouto) · [JHenTai](https://github.com/jiangtian616/JHenTai/tree/f6996bb9ef6f18a695c512b58f9d94c757d5ec52) · [E-Hentai API](https://ehwiki.org/wiki/API)
