using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DeadlockTools.Core;
using DeadlockTools.Core.Blender;
using DeadlockTools.Core.Export;
using NUnit.Framework;

namespace DeadlockTools.Tests;

/// <summary>The add-on is a separate program; these keep the two sides of the contract in step.</summary>
public class AddonContractTests
{
    private static string AddonFile(params string[] parts) => Path.Combine([ArchitectureTests.RepoRoot(), "blender", .. parts]);

    /// <summary>
    /// blender/tests/fixtures/app_manifest.json is the manifest the app writes for its sample; the add-on's tests
    /// load it. Regenerate with DEADLOCK_TOOLS_UPDATE_FIXTURES=1 after a deliberate change.
    /// </summary>
    [Test]
    public void TheAddonFixtureIsWhatTheAppWrites()
    {
        var path = AddonFile("tests", "fixtures", "app_manifest.json");
        var json = ManifestTests.Sample().ToJson().ReplaceLineEndings("\n") + "\n";
        if (Environment.GetEnvironmentVariable("DEADLOCK_TOOLS_UPDATE_FIXTURES") == "1")
        {
            File.WriteAllText(path, json, new UTF8Encoding(false));
        }

        Assert.That(File.Exists(path), Is.True, $"{path} is missing; run the tests with DEADLOCK_TOOLS_UPDATE_FIXTURES=1.");
        Assert.That(File.ReadAllText(path).ReplaceLineEndings("\n"), Is.EqualTo(json),
            "The app now writes a different manifest. If that is deliberate, regenerate the fixture with DEADLOCK_TOOLS_UPDATE_FIXTURES=1 and run the add-on tests.");
    }

    /// <summary>A rename is one edit in Directory.Build.props plus these two files, and this test says which.</summary>
    [Test]
    public void TheAddonUsesTheAppsNames()
    {
        var props = XDocument.Load(Path.Combine(ArchitectureTests.RepoRoot(), "Directory.Build.props"));
        string Prop(string name) => props.Descendants(name).Single().Value;

        var branding = File.ReadAllText(AddonFile("deadlock_tools_blender", "branding.py"));
        string Py(string name) => Regex.Match(branding, $"^{name} = \"(.*)\"\\r?$", RegexOptions.Multiline).Groups[1].Value;

        var toml = File.ReadAllText(AddonFile("deadlock_tools_blender", "blender_manifest.toml"));
        string Toml(string name) => Regex.Match(toml, $"^{name} = \"(.*)\"\\r?$", RegexOptions.Multiline).Groups[1].Value;

        Assert.Multiple(() =>
        {
            Assert.That(Py("PRODUCT_NAME"), Is.EqualTo(Prop("DtProductName")), "branding.py PRODUCT_NAME");
            Assert.That(Py("DISCLAIMER"), Is.EqualTo(Prop("DtDisclaimer")), "branding.py DISCLAIMER");
            Assert.That(Py("DATA_FOLDER_NAME"), Is.EqualTo(Prop("DtDataFolderName")), "branding.py DATA_FOLDER_NAME");
            Assert.That(Py("ADDON_ID"), Is.EqualTo(Prop("DtAddonId")), "branding.py ADDON_ID");
            Assert.That(Py("CONNECTION_FILE_NAME"), Is.EqualTo(BlenderConnection.FileName), "branding.py CONNECTION_FILE_NAME");
            Assert.That(Toml("id"), Is.EqualTo(Prop("DtAddonId")), "blender_manifest.toml id");
            Assert.That(Toml("name"), Is.EqualTo(Prop("DtProductName")), "blender_manifest.toml name");
            Assert.That(toml, Does.Contain("SPDX:GPL-3.0-or-later"));
        });
    }
}

public class BlenderLinkTests
{
    private string folder = "";

    [SetUp]
    public void SetUp() => folder = Directory.CreateTempSubdirectory("dt-link-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(folder, recursive: true);

    private string WriteConnection(string json)
    {
        var path = Path.Combine(folder, BlenderConnection.FileName);
        File.WriteAllText(path, json);
        return path;
    }

    private static BlenderConnection Connection(int pid = int.MaxValue) => new(1, 50123, "secret-token", pid, "0.1.0", "5.2.2 LTS", "2026-12-20T12:00:00Z");

    [Test]
    public void ReadsTheConnectionFile()
    {
        var path = WriteConnection("""{"protocol": 1, "port": 50123, "token": "abc", "pid": 42, "addon_version": "0.1.0", "blender_version": "5.2.2 LTS", "started_utc": "2026-12-20T12:00:00Z"}""");
        var c = BlenderConnection.Read(path);
        Assert.That((c.Port, c.Token, c.Pid, c.BlenderVersion), Is.EqualTo((50123, "abc", 42, "5.2.2 LTS")));
    }

    [Test]
    public void ConnectionFileProblemsSayWhatToDo()
    {
        Assert.That(Assert.Throws<BlenderLinkException>(() => BlenderConnection.Read(Path.Combine(folder, "none.json")))!.Message,
            Does.Contain("Blender is not listening").And.Contain("blender install"));
        Assert.That(Assert.Throws<BlenderLinkException>(() => BlenderConnection.Read(WriteConnection("{nope")))!.Message, Does.Contain("not valid"));
        Assert.That(Assert.Throws<BlenderLinkException>(() => BlenderConnection.Read(WriteConnection("""{"protocol": 1, "port": 0, "token": ""}""")))!.Message,
            Does.Contain("no port or token"));
        Assert.That(Assert.Throws<BlenderLinkException>(() => BlenderConnection.Read(WriteConnection("""{"protocol": 2, "port": 5, "token": "t"}""")))!.Message,
            Does.Contain("protocol 2"));
    }

    [Test]
    public async Task AnImportCarriesTheTokenAndWaitsForTheJob()
    {
        var requests = new List<(HttpMethod Method, string Url, string? Auth, string? Body, long? Length)>();
        var answers = new Queue<(HttpStatusCode, string)>([
            (HttpStatusCode.Accepted, """{"status": "queued", "job": 7}"""),
            (HttpStatusCode.OK, """{"status": "running", "job": 7}"""),
            (HttpStatusCode.OK, """{"status": "imported", "job": 7, "hero": "Haze", "collection": "Haze.001", "objects": 9, "actions": 197, "start_action": "Haze | weapon_stand_idle", "frame_range": [1, 61], "fps": 30.0, "warnings": ["w"], "seconds": 8.5}"""),
        ]);
        using var http = new HttpClient(new FakeHandler(request =>
        {
            requests.Add((request.Method, request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(),
                request.Content?.ReadAsStringAsync().Result, request.Content?.Headers.ContentLength));
            var (code, body) = answers.Dequeue();
            return new HttpResponseMessage(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }));

        var manifest = Path.Combine(folder, "manifest.json");
        var result = await new BlenderLink(http, Connection()).ImportAsync(manifest, new BlenderImportOptions(FrameRateChoice.Keep, BoneDirection.Connected, AtCursor: true, FitTimeline: false), null, CancellationToken.None);

        Assert.That(result.Imported, Is.True);
        Assert.That((result.Collection, result.Actions, result.StartAction, result.Fps), Is.EqualTo(("Haze.001", 197, "Haze | weapon_stand_idle", 30.0)));
        Assert.That(result.FrameRange, Is.EqualTo(new[] { 1, 61 }));
        Assert.That(result.Warnings, Is.EqualTo(new[] { "w" }));
        Assert.That(requests.Select(static r => (r.Method.Method, r.Url)), Is.EqualTo(new[]
        {
            ("POST", "http://127.0.0.1:50123/v1/import"),
            ("GET", "http://127.0.0.1:50123/v1/jobs/7"),
            ("GET", "http://127.0.0.1:50123/v1/jobs/7"),
        }));
        Assert.That(requests.All(static r => r.Auth == "Bearer secret-token"), Is.True);
        Assert.That(requests[0].Length, Is.EqualTo(Encoding.UTF8.GetByteCount(requests[0].Body!)), "the listener requires Content-Length");
        var body = JsonNode.Parse(requests[0].Body!)!;
        Assert.That(body["manifest"]!.GetValue<string>(), Is.EqualTo(manifest));
        Assert.That(body["frame_rate"]!.GetValue<string>(), Is.EqualTo("keep"));
        Assert.That(body["bones"]!.GetValue<string>(), Is.EqualTo("connected"));
        Assert.That((body["at_cursor"]!.GetValue<bool>(), body["fit_timeline"]!.GetValue<bool>()), Is.EqualTo((true, false)));
    }

    [Test]
    public void OnlyChosenOptionsAskForANewerAddon()
    {
        var chosen = new BlenderImportOptions(Bones: BoneDirection.Balanced);
        Assert.Multiple(() =>
        {
            Assert.That(chosen.NeedsNewerAddon("0.1.0"), Is.True);
            Assert.That(chosen.NeedsNewerAddon(null), Is.True);
            Assert.That(chosen.NeedsNewerAddon(BlenderImportOptions.NeedsAddon.ToString()), Is.False);
            Assert.That(new BlenderImportOptions(FrameRateChoice.Switch).NeedsNewerAddon("0.1.0"), Is.False, "0.1.0 knows the frame rate rule");
        });
        var toml = File.ReadAllText(Path.Combine(ArchitectureTests.RepoRoot(), "blender", AddonInstaller.AddonFolderName, "blender_manifest.toml"));
        var shipped = Regex.Match(toml, "(?m)^version = \"(.+)\"").Groups[1].Value;
        Assert.That(chosen.NeedsNewerAddon(shipped), Is.False, "the add-on in this repository knows every option");
    }

    [Test]
    public async Task ARefusedManifestComesBackAsAFailureWithItsReason()
    {
        using var http = new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"status": "failed", "error": "Only a manifest.json can be imported, not x.gltf."}""", Encoding.UTF8, "application/json"),
        }));
        var result = await new BlenderLink(http, Connection()).ImportAsync(Path.Combine(folder, "x.gltf"), new BlenderImportOptions(), null, CancellationToken.None);
        Assert.That((result.Status, result.Error), Is.EqualTo(("failed", "Only a manifest.json can be imported, not x.gltf.")));
    }

    [Test]
    public void AnAddonFromBeforeMapsIsNotSentOne()
    {
        var asked = 0;
        using var http = new HttpClient(new FakeHandler(_ =>
        {
            asked++;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"status": "imported", "objects": 3}""", Encoding.UTF8, "application/json") };
        }));
        var manifest = Path.Combine(folder, PackageManifest.FileName);
        Task<BlenderImportResult> Send(string addon) =>
            new BlenderLink(http, Connection() with { AddonVersion = addon }).ImportAsync(manifest, new BlenderImportOptions(), null, CancellationToken.None);

        File.WriteAllText(manifest, (ManifestTests.Sample() with { Kind = AssetKind.Map }).ToJson());
        Assert.That(Assert.ThrowsAsync<BlenderLinkException>(() => Send("0.1.1"))!.Message, Does.Contain("cannot read maps"));
        Assert.That(asked, Is.Zero);
        Assert.That(Send("0.1.2").Result.Describe(), Is.EqualTo("3 objects"));

        File.WriteAllText(manifest, ManifestTests.Sample().ToJson());
        Assert.That(Send("0.1.1").Result.Imported, Is.True, "heroes still go to an older one");
    }

    [Test]
    public void AWrongTokenAndAClosedBlenderAreExplained()
    {
        using var refused = new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent("""{"error": "Missing or wrong token."}""", Encoding.UTF8, "application/json"),
        }));
        Assert.That(Assert.ThrowsAsync<BlenderLinkException>(() => new BlenderLink(refused, Connection()).StatusAsync(CancellationToken.None))!.Message,
            Does.Contain("refused the token"));

        using var closed = new HttpClient(new FakeHandler(_ => throw new HttpRequestException("No connection could be made")));
        Assert.That(Assert.ThrowsAsync<BlenderLinkException>(() => new BlenderLink(closed, Connection(pid: int.MaxValue)).StatusAsync(CancellationToken.None))!.Message,
            Does.Contain("not answering on 127.0.0.1:50123").And.Contain("no longer running"));
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}

/// <summary>The add-on in a real Blender. Set DEADLOCK_TOOLS_BLENDER to blender.exe to run these.</summary>
[Category("RequiresBlender")]
[NonParallelizable]
public class BlenderAddonTests
{
    private static string Blender()
    {
        var blender = Environment.GetEnvironmentVariable("DEADLOCK_TOOLS_BLENDER");
        if (string.IsNullOrEmpty(blender))
        {
            Assert.Ignore("Set DEADLOCK_TOOLS_BLENDER to blender.exe to run the add-on tests.");
        }

        return blender!;
    }

    private static Process Start(string blender, string script, params string[] extra)
    {
        var start = new ProcessStartInfo(blender) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in new[] { "--background", "--factory-startup", "--python-exit-code", "1", "--python", script }.Concat(extra))
        {
            start.ArgumentList.Add(arg);
        }

        return Process.Start(start)!;
    }

    [Test]
    public void TheAddonTestsPassInBlender()
    {
        using var process = Start(Blender(), Path.Combine(ArchitectureTests.RepoRoot(), "blender", "tests", "run_tests.py"));
        var stderr = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        Assert.That(process.WaitForExit(TimeSpan.FromMinutes(5)), Is.True, "Blender did not finish");
        var summary = output.Split('\n').LastOrDefault(static l => l.StartsWith("ADDON TESTS:", StringComparison.Ordinal));
        TestContext.Out.WriteLine(summary);
        Assert.That(process.ExitCode, Is.Zero, output + stderr.Result);
        Assert.That(summary, Does.Contain(" 0 failed, 0 errors"));
    }

    /// <summary>The app's client and the add-on's listener, end to end: a background Blender serves one import.</summary>
    [Test]
    public async Task TheAppSendsAPackageIntoBlender()
    {
        var folder = Directory.CreateTempSubdirectory("dt-send-").FullName;
        var connectionPath = Path.Combine(folder, BlenderConnection.FileName);
        using var process = Start(Blender(), Path.Combine(ArchitectureTests.RepoRoot(), "blender", "tests", "serve_once.py"), "--", folder);
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            var waited = Stopwatch.StartNew();
            while (!File.Exists(connectionPath) && !process.HasExited && waited.Elapsed < TimeSpan.FromSeconds(60))
            {
                await Task.Delay(100);
            }

            if (!File.Exists(connectionPath))
            {
                // Only now wait for Blender's output: it ends when Blender exits.
                Assert.Fail("the listener wrote no connection file: " + await stdout + await stderr);
            }
            var connection = BlenderConnection.Read(connectionPath);
            using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };

            Assert.That(Assert.ThrowsAsync<BlenderLinkException>(() => new BlenderLink(http, connection with { Token = "guess" }).StatusAsync(CancellationToken.None))!.Message,
                Does.Contain("refused the token"));

            var link = new BlenderLink(http, connection);
            var status = await link.StatusAsync(CancellationToken.None);
            Assert.That(status.Protocol, Is.EqualTo(1));

            var result = await link.ImportAsync(Path.Combine(folder, "Testy_1", "manifest.json"), new BlenderImportOptions(), null, CancellationToken.None);
            Assert.That(result.Status, Is.EqualTo("imported"), result.Error);
            Assert.That((result.Hero, result.Collection, result.Actions, result.StartAction), Is.EqualTo(("Testy", "Testy", 4, "Testy | weapon_stand_idle")));
            Assert.That(result.FrameRange, Is.EqualTo(new[] { 1, 31 }));
            Assert.That(result.Fps, Is.EqualTo(30));

            Assert.That(process.WaitForExit(TimeSpan.FromSeconds(60)), Is.True, "Blender did not exit after the import");
            Assert.That(process.ExitCode, Is.Zero, await stdout + await stderr);
            Assert.That(File.Exists(Path.Combine(folder, "sent.blend")), Is.True);
            Assert.That(File.Exists(connectionPath), Is.False, "the listener removes its connection file when it stops");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
            }

            Directory.Delete(folder, recursive: true);
        }
    }
}
