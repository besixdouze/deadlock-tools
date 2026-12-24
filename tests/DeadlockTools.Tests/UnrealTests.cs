using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DeadlockTools.Core.Blender;
using DeadlockTools.Core.Compatibility;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Export;
using DeadlockTools.Core.Game;
using DeadlockTools.Core.Unreal;
using DeadlockTools.Source2;
using DeadlockTools.Source2.Export;
using DeadlockTools.Source2.Heroes;
using DeadlockTools.Source2.Vpk;
using NUnit.Framework;

namespace DeadlockTools.Tests;

/// <summary>The Unreal plugin is a separate program; these keep the two sides of the contract in step.</summary>
public class UnrealContractTests
{
    private static string PluginFile(params string[] parts) => Path.Combine([ArchitectureTests.RepoRoot(), "unreal", UnrealPluginInstaller.PluginName, .. parts]);

    private static string Python(string name) => PluginFile("Content", "Python", "deadlock_tools_unreal", name);

    [Test]
    public void ThePluginUsesTheAppsNames()
    {
        var props = XDocument.Load(Path.Combine(ArchitectureTests.RepoRoot(), "Directory.Build.props"));
        string Prop(string name) => props.Descendants(name).Single().Value;

        var branding = File.ReadAllText(Python("branding.py"));
        string Py(string name) => Regex.Match(branding, $"^{name} = \"(.*)\"\\r?$", RegexOptions.Multiline).Groups[1].Value;

        var descriptor = JsonNode.Parse(File.ReadAllText(PluginFile(UnrealPluginInstaller.DescriptorName)))!;
        Assert.Multiple(() =>
        {
            Assert.That(Py("PRODUCT_NAME"), Is.EqualTo(Prop("DtProductName")), "branding.py PRODUCT_NAME");
            Assert.That(Py("DISCLAIMER"), Is.EqualTo(Prop("DtDisclaimer")), "branding.py DISCLAIMER");
            Assert.That(Py("DATA_FOLDER_NAME"), Is.EqualTo(Prop("DtDataFolderName")), "branding.py DATA_FOLDER_NAME");
            Assert.That(Py("PLUGIN_NAME"), Is.EqualTo(UnrealPluginInstaller.PluginName), "branding.py PLUGIN_NAME");
            Assert.That(Py("CONNECTION_FILE_NAME"), Is.EqualTo(UnrealConnection.FileName), "branding.py CONNECTION_FILE_NAME");
            Assert.That((string)descriptor["FriendlyName"]!, Is.EqualTo(Prop("DtProductName")), "the plugin's FriendlyName");
            Assert.That((string)descriptor["Description"]!, Does.Contain(Prop("DtDisclaimer")), "the plugin's Description");
            Assert.That(UnrealPluginInstaller.ShippedVersion(), Is.EqualTo(Version.Parse((string)descriptor["VersionName"]!)));
        });
    }

    /// <summary>
    /// Unreal Engine's licence does not allow GPL code in a plugin, so the plugin is MIT like the app, and nothing of
    /// the GPL add-on may be pasted into it by mistake.
    /// </summary>
    [Test]
    public void EveryPluginFileIsMit()
    {
        var files = Directory.EnumerateFiles(PluginFile(), "*.py", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Combine(ArchitectureTests.RepoRoot(), "unreal", "tests"), "*.py"))
            .Where(static f => !f.Contains("__pycache__", StringComparison.Ordinal)).ToList();
        Assert.That(files, Has.Count.GreaterThan(8));
        Assert.Multiple(() =>
        {
            foreach (var file in files)
            {
                Assert.That(File.ReadLines(file).First(), Is.EqualTo("# SPDX-License-Identifier: MIT"), file);
            }

            Assert.That(File.ReadAllText(PluginFile("LICENSE")).ReplaceLineEndings("\n"),
                Is.EqualTo(File.ReadAllText(Path.Combine(ArchitectureTests.RepoRoot(), "LICENSE")).ReplaceLineEndings("\n")), "the plugin carries the app's MIT licence");
        });
    }

    /// <summary>
    /// Both programs check manifest.json with the same reader. Below its header each copy differs in one line, the
    /// word it uses for itself; a fix made in one must be made in the other.
    /// </summary>
    [Test]
    public void TheTwoManifestReadersStayInStep()
    {
        static string Body(string path)
        {
            var text = File.ReadAllText(path).ReplaceLineEndings("\n");
            var lines = text[text.IndexOf("\nimport json\n", StringComparison.Ordinal)..].Split('\n');
            return string.Join('\n', lines.Where(static l => !l.StartsWith("PROGRAM = ", StringComparison.Ordinal) && !l.StartsWith("# The word for this program", StringComparison.Ordinal)));
        }

        var addon = Path.Combine(ArchitectureTests.RepoRoot(), "blender", AddonInstaller.AddonFolderName, "package.py");
        Assert.That(Body(Python("package.py")), Is.EqualTo(Body(addon)), "unreal/.../package.py and blender/.../package.py differ below their headers");
    }
}

public class UnrealLinkTests
{
    private string folder = "";

    [SetUp]
    public void SetUp() => folder = Directory.CreateTempSubdirectory("dt-unreal-link-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(folder, recursive: true);

    private string WriteConnection(string json)
    {
        var path = Path.Combine(folder, UnrealConnection.FileName);
        File.WriteAllText(path, json);
        return path;
    }

    private static UnrealConnection Connection(int pid = int.MaxValue) =>
        new(1, 50321, "secret-token", pid, "0.1.0", "5.8.4", "Demo", @"C:\Demo\Demo.uproject", "2026-12-22T12:00:00Z");

    [Test]
    public void ReadsTheConnectionFile()
    {
        var path = WriteConnection("""{"protocol": 1, "port": 50321, "token": "abc", "pid": 42, "plugin_version": "0.1.0", "engine_version": "5.8.4", "project": "Demo", "project_file": "C:\\Demo\\Demo.uproject", "started_utc": "2026-12-22T12:00:00Z"}""");
        var c = UnrealConnection.Read(path);
        Assert.That((c.Port, c.Token, c.Pid, c.EngineVersion, c.Project, c.ProjectFile), Is.EqualTo((50321, "abc", 42, "5.8.4", "Demo", @"C:\Demo\Demo.uproject")));
    }

    [Test]
    public void ConnectionFileProblemsSayWhatToDo()
    {
        Assert.That(Assert.Throws<UnrealLinkException>(() => UnrealConnection.Read(Path.Combine(folder, "none.json")))!.Message,
            Does.Contain("Unreal Engine is not listening").And.Contain("unreal install"));
        Assert.That(Assert.Throws<UnrealLinkException>(() => UnrealConnection.Read(WriteConnection("{nope")))!.Message, Does.Contain("not valid"));
        Assert.That(Assert.Throws<UnrealLinkException>(() => UnrealConnection.Read(WriteConnection("""{"protocol": 1, "port": 0, "token": ""}""")))!.Message,
            Does.Contain("no port or token"));
        Assert.That(Assert.Throws<UnrealLinkException>(() => UnrealConnection.Read(WriteConnection("""{"protocol": 2, "port": 5, "token": "t"}""")))!.Message,
            Does.Contain("protocol 2"));
    }

    [Test]
    public async Task AnImportCarriesTheTokenAndWaitsForTheJob()
    {
        var requests = new List<(HttpMethod Method, string Url, string? Auth, string? Body, long? Length)>();
        var answers = new Queue<(HttpStatusCode, string)>([
            (HttpStatusCode.Accepted, """{"status": "queued", "job": 3}"""),
            (HttpStatusCode.OK, """{"status": "running", "job": 3}"""),
            (HttpStatusCode.OK, """{"status": "imported", "job": 3, "hero": "Haze", "folder": "/Game/Heroes/Haze", "skeletal_mesh": "/Game/Heroes/Haze/SK_Haze.SK_Haze", "skeleton": "/Game/Heroes/Haze/SKEL_Haze.SKEL_Haze", "animations": 197, "materials": 5, "textures": 15, "assets": 219, "updated": false, "fps": 30, "seconds": 20.5, "warnings": ["w"]}"""),
        ]);
        using var http = new HttpClient(new FakeHandler(request =>
        {
            requests.Add((request.Method, request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(),
                request.Content?.ReadAsStringAsync().Result, request.Content?.Headers.ContentLength));
            var (code, body) = answers.Dequeue();
            return new HttpResponseMessage(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }));

        var manifest = Path.Combine(folder, "manifest.json");
        var result = await new UnrealLink(http, Connection()).ImportAsync(manifest, "/Game/Heroes", null, CancellationToken.None);

        Assert.That(result.Imported, Is.True);
        Assert.That((result.Folder, result.Animations, result.Materials, result.Textures, result.Updated, result.Fps), Is.EqualTo(("/Game/Heroes/Haze", 197, 5, 15, false, 30.0)));
        Assert.That(result.SkeletalMesh, Does.EndWith("SK_Haze"));
        Assert.That(result.Warnings, Is.EqualTo(new[] { "w" }));
        Assert.That(result.Describe(), Is.EqualTo("Imported Haze in /Game/Heroes/Haze: 1 skeletal mesh, 197 animations, 5 materials, 15 textures"));
        Assert.That(requests.Select(static r => (r.Method.Method, r.Url)), Is.EqualTo(new[]
        {
            ("POST", "http://127.0.0.1:50321/v1/import"),
            ("GET", "http://127.0.0.1:50321/v1/jobs/3"),
            ("GET", "http://127.0.0.1:50321/v1/jobs/3"),
        }));
        Assert.That(requests.All(static r => r.Auth == "Bearer secret-token"), Is.True);
        Assert.That(requests[0].Length, Is.EqualTo(Encoding.UTF8.GetByteCount(requests[0].Body!)), "the listener requires Content-Length");
        var body = JsonNode.Parse(requests[0].Body!)!;
        Assert.That(body["manifest"]!.GetValue<string>(), Is.EqualTo(manifest));
        Assert.That(body["destination"]!.GetValue<string>(), Is.EqualTo("/Game/Heroes"));
    }

    [Test]
    public async Task WithoutADestinationHeroesGoUnderTheDefaultFolder()
    {
        string? sent = null;
        using var http = new HttpClient(new FakeHandler(request =>
        {
            sent = request.Content!.ReadAsStringAsync().Result;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"status": "imported", "updated": true, "hero": "Haze", "folder": "/Game/DeadlockTools/Haze", "animations": 1, "materials": 1, "textures": 1}""", Encoding.UTF8, "application/json") };
        }));
        var result = await new UnrealLink(http, Connection()).ImportAsync(Path.Combine(folder, "manifest.json"), null, null, CancellationToken.None);
        Assert.That(JsonNode.Parse(sent!)!["destination"]!.GetValue<string>(), Is.EqualTo(UnrealLink.DefaultDestination));
        Assert.That(result.Describe(), Is.EqualTo("Updated Haze in /Game/DeadlockTools/Haze: 1 skeletal mesh, 1 animation, 1 material, 1 texture"));
    }

    [Test]
    public async Task ARefusedManifestComesBackAsAFailureWithItsReason()
    {
        using var http = new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"status": "failed", "error": "Only a manifest.json can be imported, not x.gltf."}""", Encoding.UTF8, "application/json"),
        }));
        var result = await new UnrealLink(http, Connection()).ImportAsync(Path.Combine(folder, "x.gltf"), null, null, CancellationToken.None);
        Assert.That((result.Imported, result.Status, result.Error), Is.EqualTo((false, "failed", "Only a manifest.json can be imported, not x.gltf.")));
    }

    [Test]
    public void AWrongTokenABusyEditorAndAClosedOneAreExplained()
    {
        using var refused = new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent("""{"error": "Missing or wrong token."}""", Encoding.UTF8, "application/json"),
        }));
        Assert.That(Assert.ThrowsAsync<UnrealLinkException>(() => new UnrealLink(refused, Connection()).StatusAsync(CancellationToken.None))!.Message,
            Does.Contain("refused the token"));

        using var busy = new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
        {
            Content = new StringContent("""{"error": "Unreal is busy with other imports; try again in a moment."}""", Encoding.UTF8, "application/json"),
        }));
        Assert.That(Assert.ThrowsAsync<UnrealLinkException>(() => new UnrealLink(busy, Connection()).ImportAsync("m", null, null, CancellationToken.None))!.Message,
            Does.Contain("is busy").And.Contain("try again"));

        using var closed = new HttpClient(new FakeHandler(_ => throw new HttpRequestException("No connection could be made")));
        Assert.That(Assert.ThrowsAsync<UnrealLinkException>(() => new UnrealLink(closed, Connection(pid: int.MaxValue)).StatusAsync(CancellationToken.None))!.Message,
            Does.Contain("not answering on 127.0.0.1:50321").And.Contain("no longer running"));
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}

public class UnrealPluginInstallerTests
{
    private string folder = "";
    private string project = "";

    [SetUp]
    public void SetUp()
    {
        folder = Directory.CreateTempSubdirectory("dt-unreal-install-").FullName;
        project = UnrealPluginTests.WriteProject(folder, "Demo");
    }

    [TearDown]
    public void TearDown() => Directory.Delete(folder, recursive: true);

    private static string Source() => UnrealPluginInstaller.FindPluginSource() ?? throw new AssertionException("unreal/DeadlockTools was not found from the test folder");

    [Test]
    public void InstallsThePluginIntoTheProjectAndLeavesTheProjectFileAlone()
    {
        var before = File.ReadAllBytes(project);
        Assert.That(UnrealPluginInstaller.InstalledVersion(project), Is.Null);

        var result = UnrealPluginInstaller.Install(project, Source());

        Assert.That(result.Installed, Is.True, result.Message);
        var target = Path.Combine(folder, "Plugins", UnrealPluginInstaller.PluginName);
        Assert.Multiple(() =>
        {
            Assert.That(result.Message, Does.Contain(target).And.Contain("restart the editor"));
            Assert.That(UnrealPluginInstaller.InstallFolder(project), Is.EqualTo(target));
            Assert.That(UnrealPluginInstaller.InstalledVersion(project), Is.EqualTo(UnrealPluginInstaller.ShippedVersion()).And.Not.Null);
            Assert.That(File.Exists(Path.Combine(target, "Content", "Python", "init_unreal.py")), Is.True);
            Assert.That(File.Exists(Path.Combine(target, "Content", "Python", "deadlock_tools_unreal", "importer.py")), Is.True);
            Assert.That(File.Exists(Path.Combine(target, "LICENSE")), Is.True);
            Assert.That(Directory.EnumerateDirectories(target, "__pycache__", SearchOption.AllDirectories), Is.Empty);
            Assert.That(File.ReadAllBytes(project), Is.EqualTo(before), "the .uproject must not be edited");
        });
    }

    [Test]
    public void InstallingAgainReplacesTheOldCopyAndTouchesNothingElse()
    {
        var target = UnrealPluginInstaller.InstallFolder(project);
        Directory.CreateDirectory(Path.Combine(target, "Content", "Python"));
        File.WriteAllText(Path.Combine(target, "Content", "Python", "left_over.py"), "old");
        var other = Path.Combine(folder, "Plugins", "SomeoneElses");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "keep.txt"), "theirs");

        Assert.That(UnrealPluginInstaller.Install(project, Source()).Installed, Is.True);

        Assert.That(File.Exists(Path.Combine(target, "Content", "Python", "left_over.py")), Is.False);
        Assert.That(File.ReadAllText(Path.Combine(other, "keep.txt")), Is.EqualTo("theirs"));
    }

    [Test]
    public void AFileThatIsNotAProjectIsRefusedWithTheReason()
    {
        Assert.That(UnrealPluginInstaller.CheckProject(null), Does.Contain("No Unreal project chosen"));
        Assert.That(UnrealPluginInstaller.CheckProject(Path.Combine(folder, "notes.txt")), Does.Contain("not a .uproject"));
        var missing = Path.Combine(folder, "Gone.uproject");
        Assert.That(UnrealPluginInstaller.Install(missing, Source()), Is.EqualTo(new UnrealInstallResult(false, $"No project at {missing}.")));
        Assert.That(UnrealPluginInstaller.Install(project, folder).Message, Does.Contain("not complete"));
        Assert.That(Directory.Exists(Path.Combine(folder, "Plugins")), Is.False, "a refused install writes nothing");
    }
}

/// <summary>
/// The plugin in a real Unreal Engine, without the editor's window. Set DEADLOCK_TOOLS_UNREAL to UnrealEditor-Cmd.exe
/// and DEADLOCK_TOOLS_GAME_DIR to the Deadlock folder: the import needs a real hero.
/// </summary>
[Category("RequiresUnreal")]
[Category("RequiresGame")]
[NonParallelizable]
public class UnrealPluginTests
{
    private string folder = "";
    private string project = "";
    private string manifest = "";
    private string prop = "";
    private string engine = "";

    /// <summary>A blank project: Unreal needs no more than this file.</summary>
    internal static string WriteProject(string folder, string name)
    {
        var path = Path.Combine(folder, name + ".uproject");
        File.WriteAllText(path, """{ "FileVersion": 3, "EngineAssociation": "", "Category": "", "Description": "" }""");
        return path;
    }

    [OneTimeSetUp]
    public void ExportAHeroAndMakeAProject()
    {
        engine = Environment.GetEnvironmentVariable("DEADLOCK_TOOLS_UNREAL") ?? "";
        var game = Environment.GetEnvironmentVariable("DEADLOCK_TOOLS_GAME_DIR");
        if (engine.Length == 0 || string.IsNullOrEmpty(game))
        {
            Assert.Ignore("Set DEADLOCK_TOOLS_UNREAL to UnrealEditor-Cmd.exe and DEADLOCK_TOOLS_GAME_DIR to the Deadlock folder to run the plugin tests.");
        }

        Assert.That(File.Exists(engine), Is.True, $"No Unreal Engine at {engine}");
        var install = new SteamGameLocator().Validate(game!);
        Assert.That(install.IsSuccess, Is.True, install.Error);

        folder = Directory.CreateTempSubdirectory("dt-unreal-").FullName;
        using (var session = GameSession.Open(install.Value!))
        {
            var exporter = new GltfPackageExporter(session, new HeroCatalog(session), new OverridesFile { LastTestedBuild = session.Install.Build });
            manifest = exporter.Export(new ExportRequest("hero_haze", ["weapon_stand_idle", "weapon_run_n", "jump_ground"], Path.Combine(folder, "exports")),
                new Progress<JobProgress>(), CancellationToken.None).ManifestPath;
            prop = PropGameTests.ExportOneWithoutSkeleton(session, exporter, Path.Combine(folder, "exports")).ManifestPath;
        }

        project = WriteProject(Directory.CreateDirectory(Path.Combine(folder, "Project")).FullName, "DtPluginTest");
        var installed = UnrealPluginInstaller.Install(project, UnrealPluginInstaller.FindPluginSource()!);
        Assert.That(installed.Installed, Is.True, installed.Message);
    }

    /// <summary>
    /// Unreal starts a cache server (zenserver.exe) that outlives the editor by a few seconds and holds a lock in the
    /// cache folder until it leaves by itself.
    /// </summary>
    [OneTimeTearDown]
    public void RemoveTheProject()
    {
        if (folder.Length == 0 || !Directory.Exists(folder))
        {
            return;
        }

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Delete(folder, recursive: true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 60)
            {
                Thread.Sleep(1000);
            }
        }
    }

    /// <summary>Unreal reads a backslash in -script as an escape, so the path goes in with forward slashes.</summary>
    private Process Start(string script, params (string Name, string Value)[] environment)
    {
        var start = new ProcessStartInfo(engine) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add(project);
        start.ArgumentList.Add("-run=pythonscript");
        start.ArgumentList.Add("-script=" + Path.Combine(ArchitectureTests.RepoRoot(), "unreal", "tests", script).Replace('\\', '/'));
        foreach (var arg in new[] { "-unattended", "-nopause", "-nosplash", "-nullrhi", "-stdout" })
        {
            start.ArgumentList.Add(arg);
        }

        // The shader and asset cache stays with the test project, not in the engine's shared folders.
        start.Environment["UE-LocalDataCachePath"] = Path.Combine(folder, "ddc");
        foreach (var (name, value) in environment)
        {
            start.Environment[name] = value;
        }

        return Process.Start(start)!;
    }

    [Test]
    [Order(1)]
    public void ThePluginTestsPassInUnreal()
    {
        var outcome = Path.Combine(folder, "plugin-tests.json");
        using var process = Start("run_tests.py", ("DEADLOCK_TOOLS_TEST_PACKAGE", manifest), ("DEADLOCK_TOOLS_TEST_PROP", prop), ("DEADLOCK_TOOLS_TEST_RESULT", outcome));
        var stderr = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        Assert.That(process.WaitForExit(TimeSpan.FromMinutes(15)), Is.True, "Unreal did not finish");
        Assert.That(File.Exists(outcome), Is.True, "the tests wrote no result:\n" + Tail(output) + stderr.Result);

        var result = JsonNode.Parse(File.ReadAllText(outcome))!;
        TestContext.Out.WriteLine((string)result["summary"]!);
        Assert.Multiple(() =>
        {
            Assert.That((bool)result["ok"]!, Is.True, (string)result["report"]!);
            Assert.That((bool)result["in_unreal"]!, Is.True);
            Assert.That(result["skipped"]!.AsArray(), Is.Empty, "with a package and Unreal, nothing is skipped");
            Assert.That(output, Does.Not.Contain("Deadlock Tools: listening"), "a commandlet must not start the listener by itself");
        });
    }

    /// <summary>The app's client and the plugin's listener, end to end: Unreal serves one import.</summary>
    [Test]
    [Order(2)]
    public async Task TheAppSendsAPackageIntoUnreal()
    {
        var connectionPath = Path.Combine(folder, "send", UnrealConnection.FileName);
        using var process = Start("serve_once.py", ("DEADLOCK_TOOLS_TEST_CONNECTION", connectionPath));
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            var waited = Stopwatch.StartNew();
            while (!File.Exists(connectionPath) && !process.HasExited && waited.Elapsed < TimeSpan.FromMinutes(10))
            {
                await Task.Delay(200);
            }

            if (!File.Exists(connectionPath))
            {
                Assert.Fail("the listener wrote no connection file:\n" + Tail(await stdout) + await stderr);
            }

            var connection = UnrealConnection.Read(connectionPath);
            Assert.That((connection.Project, connection.ProjectFile, connection.PluginVersion),
                Is.EqualTo(("DtPluginTest", project, UnrealPluginInstaller.ShippedVersion()!.ToString())));
            using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };

            Assert.That(Assert.ThrowsAsync<UnrealLinkException>(() => new UnrealLink(http, connection with { Token = "guess" }).StatusAsync(CancellationToken.None))!.Message,
                Does.Contain("refused the token"));

            var link = new UnrealLink(http, connection);
            var status = await link.StatusAsync(CancellationToken.None);
            Assert.That((status.Protocol, status.Project, status.Busy), Is.EqualTo((1, "DtPluginTest", false)));
            Assert.That(status.EngineVersion, Does.StartWith(UnrealPluginInstaller.TestedEngine.ToString(2)), "raise TestedEngine when the tests pass on a newer engine");

            // The first test left the hero in /Game/DeadlockToolsTest; this one goes to its own folder.
            var result = await link.ImportAsync(manifest, "/Game/SentByTheApp", null, CancellationToken.None);
            Assert.That(result.Status, Is.EqualTo("imported"), result.Error);
            Assert.Multiple(() =>
            {
                Assert.That((result.Hero, result.Folder, result.Animations, result.Updated), Is.EqualTo(("Haze", "/Game/SentByTheApp/Haze", 3, false)));
                Assert.That(result.SkeletalMesh, Is.EqualTo("/Game/SentByTheApp/Haze/SK_Haze.SK_Haze"));
                Assert.That(result.Skeleton, Is.EqualTo("/Game/SentByTheApp/Haze/SKEL_Haze.SKEL_Haze"));
                Assert.That(result.Materials, Is.GreaterThan(0));
                Assert.That(result.Textures, Is.GreaterThan(0));
                Assert.That(result.Warnings, Is.Empty);
            });

            Assert.That(process.WaitForExit(TimeSpan.FromMinutes(2)), Is.True, "Unreal did not exit after the import");
            var content = Path.Combine(Path.GetDirectoryName(project)!, "Content", "SentByTheApp", "Haze");
            Assert.Multiple(() =>
            {
                Assert.That(File.Exists(Path.Combine(content, "SK_Haze.uasset")), Is.True, "the skeletal mesh is saved in the project");
                Assert.That(File.Exists(Path.Combine(content, "Animations", "A_Haze_weapon_stand_idle.uasset")), Is.True, "each clip is saved under its short name");
                Assert.That(File.Exists(connectionPath), Is.False, "the listener removes its connection file when it stops");
            });
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    private static string Tail(string text) => text.Length > 6000 ? text[^6000..] : text;
}
