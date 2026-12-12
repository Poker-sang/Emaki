using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Emaki.TagTranslation;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Emaki.Tests;

[TestClass]
public sealed class TagDatabaseTests
{
    private const string Revision = "0123456789abcdef0123456789abcdef01234567";

    private const string Namespaces =
        """
        [
          {"namespace":"rows","data":{"language":{"name":"语言"}}},
          {"namespace":"language","data":{"japanese":{"name":"日语","intro":"简介","links":"链接"}}},
          {"namespace":"artist","data":{
            "cartoon":{"name":"卡通"},
            "art book":{"name":"画集"},
            "art":{"name":"艺术"}
          }},
          {"namespace":"group","data":{
            "art":{"name":"画室"},
            "studio":{"name":"艺术社"},
            "atelier":{"name":"艺术"}
          }}
        ]
        """;

    [TestMethod]
    public async Task FindsCanonicalNamesWithinTheirNamespace()
    {
        using var stream = OpenDocument(Namespaces);
        var database = await TagDatabase.LoadAsync(stream);

        Assert.IsTrue(stream.CanRead);
        Assert.AreEqual(new TranslatedTag("language", "japanese", "日语"), database.Find("LANGUAGE", "Japanese"));
        Assert.AreEqual("艺术", database.Find("artist", "art")?.TranslatedName);
        Assert.AreEqual("画室", database.Find("group", "art")?.TranslatedName);
        Assert.IsNull(database.Find("artist", "japanese"));
        Assert.IsNull(database.Find("rows", "language"));
        Assert.IsEmpty(database.Suggest("语言"));
    }

    [TestMethod]
    public async Task SuggestsInBothLanguagesWithStableRankingAndCanonicalKeys()
    {
        using var stream = OpenDocument(Namespaces);
        var database = await TagDatabase.LoadAsync(stream);

        var byName = database.Suggest(" ART ");
        CollectionAssert.AreEqual(
            new[] { "artist:art", "group:art", "artist:art book", "artist:cartoon" },
            byName.Select(tag => $"{tag.Namespace}:{tag.Name}").ToArray());
        var byTranslation = database.Suggest("艺术");
        CollectionAssert.AreEqual(
            new[] { "art", "atelier", "studio" },
            byTranslation.Select(tag => tag.Name).ToArray());
        var filtered = database.Suggest("艺术", "Group", limit: 1);
        Assert.AreEqual(new TranslatedTag("group", "atelier", "艺术"), filtered.Single());
        Assert.IsEmpty(database.Suggest("艺术", "unknown"));
        Assert.IsEmpty(database.Suggest("  "));
        Assert.IsEmpty(database.Suggest("art", limit: 0));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => database.Suggest("art", limit: -1));
    }

    [TestMethod]
    [DataRow("null")]
    [DataRow("[]")]
    [DataRow("[null]")]
    [DataRow("""[{"namespace":"artist","data":null}]""")]
    [DataRow("""[{"namespace":"artist","data":{"sample":null}}]""")]
    [DataRow("""[{"namespace":"artist","data":{"sample":{"name":" "}}}]""")]
    [DataRow("""[{"namespace":"artist","data":{"sample":{"name":"甲"},"Sample":{"name":"乙"}}}]""")]
    [DataRow("""
        [
          {"namespace":"artist","data":{"first":{"name":"甲"}}},
          {"namespace":"ARTIST","data":{"second":{"name":"乙"}}}
        ]
        """)]
    public async Task RejectsIncompleteOrAmbiguousTables(string namespaces)
    {
        using var stream = OpenDocument(namespaces);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => TagDatabase.LoadAsync(stream));
    }

    [TestMethod]
    [DataRow("{")]
    [DataRow("null")]
    public async Task RejectsMalformedDocuments(string json)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => TagDatabase.LoadAsync(stream));
    }

    [TestMethod]
    [DataRow(8, Revision)]
    [DataRow(7, "unversioned")]
    public async Task RejectsUnsupportedReleases(int version, string revision)
    {
        using var stream = OpenDocument(Namespaces, version, revision);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => TagDatabase.LoadAsync(stream));
    }

    [TestMethod]
    public async Task HonorsCancellationBeforeReading()
    {
        using var stream = OpenDocument(Namespaces);
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            TagDatabase.LoadAsync(stream, new CancellationToken(true)));
        Assert.AreEqual(0L, stream.Position);
    }

    private static MemoryStream OpenDocument(string namespaces, int version = 7, string revision = Revision)
    {
        var json =
            $$$"""
            {
                "version": {{{version}}},
                "head": {"sha":"{{{revision}}}"},
                "data": {{{namespaces}}}
            }
            """;
        return new MemoryStream(Encoding.UTF8.GetBytes(json));
    }
}
