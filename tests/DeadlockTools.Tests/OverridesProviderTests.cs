using System.Net;
using System.Text.Json.Nodes;
using DeadlockTools.Core.Compatibility;
using NUnit.Framework;

namespace DeadlockTools.Tests;

public class OverridesValidationTests
{
    [TestCase("""{ "schema": 1, "last_tested_build": 6916, "heroes": { "Haze": {} } }""", "hero record ID")]
    [TestCase("""{ "schema": 1, "last_tested_build": 0, "heroes": {} }""", "last_tested_build")]
    [TestCase("""{ "schema": 1, "last_tested_build": 6916, "heroes": { "hero_x": { "default_clip": "../../windows/system32" } } }""", "inside the game files")]
    [TestCase("""{ "schema": 1, "last_tested_build": 6916, "heroes": { "hero_x": { "default_clip": "C:\\evil" } } }""", "inside the game files")]
    [TestCase("""{ "schema": 1, "last_tested_build": 6916, "heroes": { "hero_x": { "weapon_meshes": ["a/b"] } } }""", "mesh:material")]
    [TestCase("""{ "schema": 1, "last_tested_build": 6916, "heroes": { "hero_x": { "display_name": "" } } }""", "display_name")]
    [TestCase("""not json""", "not valid JSON")]
    public void RejectsWithTheReason(string json, string reason)
    {
        var error = Assert.Throws<InvalidDataException>(() => OverridesFile.Parse(json));
        Assert.That(error!.Message, Does.Contain(reason));
    }

    [Test]
    public void AcceptsWeaponPartsAndGamePaths()
    {
        var file = OverridesFile.Parse("""
            { "schema": 1, "revision": 4, "last_tested_build": 6916, "heroes": {
              "hero_vampirebat": { "weapon_meshes": ["body:mina_gun"], "default_clip": "models/heroes_wip/vampirebat/clips/stand_idle.vnmclip" },
              "hero_inferno": { "weapon_meshes": [], "notes": "Shoots from the hand." } } }
            """);

        Assert.That(file.Revision, Is.EqualTo(4));
        Assert.That(file.For("hero_inferno")!.WeaponMeshes, Is.Empty);
    }

    [Test]
    public void TooLargeIsRejected() =>
        Assert.Throws<InvalidDataException>(() => OverridesFile.Parse(new string(' ', OverridesFile.MaxBytes + 1)));

    /// <summary>The JSON schema and the C# record describe the same top-level and hero fields.</summary>
    [Test]
    public void SchemaFileMatchesTheRecord()
    {
        var schema = JsonNode.Parse(File.ReadAllText(Path.Combine(ArchitectureTests.RepoRoot(), "schemas", "overrides.schema.json")))!;
        var file = JsonNode.Parse(new OverridesFile { LastTestedBuild = 1, Heroes = { ["hero_x"] = new HeroOverride() } }.ToJson())!.AsObject();

        Assert.That(file.Select(static kv => kv.Key), Is.EquivalentTo(schema["properties"]!.AsObject().Select(static kv => kv.Key)));
        var heroProperties = schema["properties"]!["heroes"]!["additionalProperties"]!["properties"]!.AsObject().Select(static kv => kv.Key);
        Assert.That(file["heroes"]!["hero_x"]!.AsObject().Select(static kv => kv.Key), Is.EquivalentTo(heroProperties));
    }
}

public class OverridesProviderTests
{
    private const string Url = "https://example.invalid/overrides.json";
    private string folder = "";

    [SetUp]
    public void MakeFolder()
    {
        folder = Path.Combine(Path.GetTempPath(), $"dt-overrides-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(folder, "app"));
        File.WriteAllText(BundledPath, Json(revision: 1, build: 6916));
    }

    [TearDown]
    public void DeleteFolder() => Directory.Delete(folder, recursive: true);

    private string BundledPath => Path.Combine(folder, "app", "overrides.json");
    private string CacheFolder => Path.Combine(folder, "data");

    private static string Json(int revision, int build) => $$"""{ "schema": 1, "revision": {{revision}}, "last_tested_build": {{build}}, "heroes": {} }""";

    private OverridesProvider Provider(Func<HttpRequestMessage, HttpResponseMessage> respond, string? url = Url) =>
        new(new HttpClient(new FakeHandler(respond)), url, CacheFolder, BundledPath);

    [Test]
    public async Task NewerDownloadIsUsedAndKept()
    {
        var choice = await Provider(_ => Ok(Json(revision: 2, build: 6920))).LoadAsync(allowDownload: true, CancellationToken.None);

        Assert.That(choice.Source, Is.EqualTo("downloaded"));
        Assert.That(choice.File!.LastTestedBuild, Is.EqualTo(6920));
        Assert.That(File.ReadAllText(Path.Combine(CacheFolder, "overrides.json")), Does.Contain("6920"));
    }

    [Test]
    public async Task ADownloadIsUsedWhenAnotherProgramHoldsTheKeptCopy()
    {
        Directory.CreateDirectory(CacheFolder);
        await using var held = new FileStream(Path.Combine(CacheFolder, "overrides.json"), FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
        await held.WriteAsync(System.Text.Encoding.UTF8.GetBytes(Json(revision: 1, build: 6916)));
        await held.FlushAsync();

        var choice = await Provider(_ => Ok(Json(revision: 2, build: 6920))).LoadAsync(allowDownload: true, CancellationToken.None);
        Assert.That((choice.Source, choice.File!.LastTestedBuild), Is.EqualTo(("downloaded", 6920)));
        Assert.That(choice.Notes, Has.Some.Contains("no copy was kept"));
    }

    [Test]
    public async Task BadDownloadNeverReplacesTheLastGoodCopy()
    {
        await Provider(_ => Ok(Json(revision: 2, build: 6920))).LoadAsync(true, CancellationToken.None);

        var choice = await Provider(_ => Ok("""{ "schema": 1, "revision": 9, "last_tested_build": 7000, "heroes": { "hero_x": { "default_clip": "../x" } } }"""))
            .LoadAsync(true, CancellationToken.None);

        Assert.That(choice.Source, Is.EqualTo("last good copy"));
        Assert.That(choice.File!.Revision, Is.EqualTo(2));
        Assert.That(choice.Notes, Has.Some.Contains("rejected"));
        Assert.That(File.ReadAllText(Path.Combine(CacheFolder, "overrides.json")), Does.Contain("6920"));
    }

    [Test]
    public async Task NetworkFailureFallsBackToTheBundledCopy()
    {
        var choice = await Provider(_ => throw new HttpRequestException("no route")).LoadAsync(true, CancellationToken.None);

        Assert.That(choice.Source, Is.EqualTo("bundled"));
        Assert.That(choice.Notes, Has.Some.Contains("no route"));
    }

    [Test]
    public async Task ServerErrorFallsBack()
    {
        var choice = await Provider(_ => new HttpResponseMessage(HttpStatusCode.NotFound)).LoadAsync(true, CancellationToken.None);
        Assert.That(choice.Source, Is.EqualTo("bundled"));
        Assert.That(choice.Notes, Has.Some.Contains("404"));
    }

    [Test]
    public async Task OlderDownloadLosesToANewerBundledCopy()
    {
        File.WriteAllText(BundledPath, Json(revision: 5, build: 6930));
        var choice = await Provider(_ => Ok(Json(revision: 2, build: 6920))).LoadAsync(true, CancellationToken.None);

        Assert.That(choice.Source, Is.EqualTo("bundled"));
        Assert.That(choice.File!.Revision, Is.EqualTo(5));
    }

    [Test]
    public async Task PlainHttpIsRefused()
    {
        var called = false;
        var choice = await Provider(_ => { called = true; return Ok(Json(9, 9)); }, "http://example.invalid/overrides.json").LoadAsync(true, CancellationToken.None);

        Assert.That(called, Is.False);
        Assert.That(choice.Source, Is.EqualTo("bundled"));
        Assert.That(choice.Notes, Has.Some.Contains("not an https address"));
    }

    [Test]
    public async Task OfflineAndUnconfiguredDoNotDownload()
    {
        var called = false;
        var offline = await Provider(_ => { called = true; return Ok(Json(9, 9)); }).LoadAsync(false, CancellationToken.None);
        var unconfigured = await Provider(_ => { called = true; return Ok(Json(9, 9)); }, url: null).LoadAsync(true, CancellationToken.None);

        Assert.That(called, Is.False);
        Assert.That(offline.Source, Is.EqualTo("bundled"));
        Assert.That(unconfigured.Notes, Has.Some.Contains("No overrides URL"));
    }

    [Test]
    public async Task NothingValidMeansNoFile()
    {
        File.WriteAllText(BundledPath, "{ broken");
        var choice = await Provider(_ => throw new HttpRequestException("down")).LoadAsync(true, CancellationToken.None);

        Assert.That(choice.File, Is.Null);
        Assert.That(choice.Notes, Has.Some.Contains("ignored"));
    }

    private static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
