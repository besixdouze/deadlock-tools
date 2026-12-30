using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DeadlockTools.Core;
using DeadlockTools.Core.Compatibility;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Export;
using DeadlockTools.Core.Game;
using DeadlockTools.Core.Unity;
using DeadlockTools.Source2;
using DeadlockTools.Source2.Export;
using DeadlockTools.Source2.Heroes;
using DeadlockTools.Source2.Vpk;
using NUnit.Framework;
using Package = DeadlockTools.Unity;

namespace DeadlockTools.Tests;

/// <summary>The Unity package is compiled by Unity, not by this solution; these keep the two sides in step.</summary>
public class UnityContractTests
{
    internal static string Folder => Path.Combine(ArchitectureTests.RepoRoot(), "unity", UnityPackageInstaller.PackageName);

    [Test]
    public void ThePackageUsesTheAppsNames()
    {
        var props = XDocument.Load(Path.Combine(ArchitectureTests.RepoRoot(), "Directory.Build.props"));
        string Prop(string name) => props.Descendants(name).Single().Value;
        var descriptor = JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, UnityPackageInstaller.DescriptorName)))!;
        Assert.Multiple(() =>
        {
            Assert.That(Package.Branding.ProductName, Is.EqualTo(Prop("DtProductName")));
            Assert.That(Package.Branding.DataFolderName, Is.EqualTo(Prop("DtDataFolderName")));
            Assert.That(Package.Branding.PackageName, Is.EqualTo(UnityPackageInstaller.PackageName));
            Assert.That(Package.Branding.ConnectionFileName, Is.EqualTo(UnityConnection.FileName));
            Assert.That(Package.Names.DefaultDestination, Is.EqualTo(UnityLink.DefaultDestination));
            Assert.That((string)descriptor["name"]!, Is.EqualTo(UnityPackageInstaller.PackageName));
            Assert.That((string)descriptor["displayName"]!, Is.EqualTo(Prop("DtProductName")));
            Assert.That((string)descriptor["description"]!, Does.Contain(Prop("DtDisclaimer")));
            Assert.That((string)descriptor["unity"]!, Is.EqualTo(UnityPackageInstaller.OldestEditor.ToString()));
            Assert.That(UnityPackageInstaller.ShippedVersion(), Is.EqualTo(Version.Parse((string)descriptor["version"]!)));
        });
    }

    /// <summary>
    /// Imported heroes name the importer by the id in its .meta file. A file without one gets a new id in every
    /// project, and two files with the same id break both.
    /// </summary>
    [Test]
    public void EveryFileIsMitAndHasItsOwnUnityId()
    {
        var entries = Directory.EnumerateFileSystemEntries(Folder, "*", SearchOption.AllDirectories).ToList();
        var ids = entries.Where(static f => f.EndsWith(".meta", StringComparison.Ordinal))
            .Select(static f => Regex.Match(File.ReadAllText(f), "^guid: ([0-9a-f]{32})", RegexOptions.Multiline).Groups[1].Value).ToList();
        Assert.Multiple(() =>
        {
            foreach (var entry in entries.Where(static f => !f.EndsWith(".meta", StringComparison.Ordinal)))
            {
                Assert.That(File.Exists(entry + ".meta"), Is.True, $"{entry} has no .meta file: open a project with the package in Unity once and copy it back");
                if (entry.EndsWith(".cs", StringComparison.Ordinal))
                {
                    Assert.That(File.ReadLines(entry).First().TrimStart('\uFEFF'), Is.EqualTo("// SPDX-License-Identifier: MIT"), entry);
                }
            }

            Assert.That(ids, Has.None.Empty.And.Unique);
            Assert.That(ids, Has.Count.GreaterThan(12));
            Assert.That(File.ReadAllText(Path.Combine(Folder, "LICENSE.md")).ReplaceLineEndings("\n"),
                Is.EqualTo(File.ReadAllText(Path.Combine(ArchitectureTests.RepoRoot(), "LICENSE")).ReplaceLineEndings("\n")), "the package carries the app's MIT licence");
        });
    }
}

/// <summary>The package's own code that needs no Unity, against what the app writes.</summary>
public class UnityPackageCodeTests
{
    private string folder = "";

    [SetUp]
    public void SetUp() => folder = Directory.CreateTempSubdirectory("dt-unity-code-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(folder, recursive: true);

    [Test]
    public void ReadsTheAppsManifest()
    {
        var package = Package.PackageManifest.Parse(ManifestTests.Sample().ToJson(), out var gltf);
        Assert.Multiple(() =>
        {
            Assert.That(gltf, Is.EqualTo("example.gltf"));
            Assert.That((package.HeroId, package.HeroName, package.StartPose, package.RestPoseWeapon), Is.EqualTo(("hero_example", "Example", "rest", "hidden")));
            Assert.That((package.Clips.Single().Fps, package.Clips.Single().Frames, package.Clips.Single().Loops), Is.EqualTo((30.0, 56L, (bool?)true)));
            Assert.That(Package.Names.Clips(package.Clips).Values.Single(), Is.EqualTo("stand_idle"));
            Assert.That((package.Meshes.Single().GltfName, package.Meshes.Single().IsWeapon), Is.EqualTo(("example.gun", true)));
            Assert.That(package.HeldMeshes, Is.EqualTo(new[] { "example.book" }), "the bag is only a part of the body, so it is not a mesh to switch off");
        });

        var old = JsonNode.Parse(ManifestTests.Sample().ToJson())!;
        old["clips"]![0]!.AsObject().Remove("loops");
        Assert.That(Package.PackageManifest.Parse(old.ToJsonString(), out _).Clips.Single().Loops, Is.Null, "a package from before the field existed");
    }

    [Test]
    public void AManifestThatPointsOutsideItsFolderIsRefused()
    {
        var bad = JsonNode.Parse(ManifestTests.Sample().ToJson())!;
        bad["gltf"] = "../secrets.gltf";
        File.WriteAllText(Path.Combine(folder, "manifest.json"), bad.ToJsonString());
        Assert.Throws<Package.ManifestException>(() => Package.PackageManifest.Load(Path.Combine(folder, "manifest.json")));
        Assert.Throws<Package.ManifestException>(() => Package.PackageManifest.Load(Path.Combine(folder, "other.json")));
        Assert.Throws<Package.ManifestException>(() => Package.PackageManifest.Parse("{\"schema\": 2}", out _));
    }

    [TestCase("Assets/Heroes", "Assets/Heroes")]
    [TestCase("Assets/Heroes/", "Assets/Heroes")]
    [TestCase("Assets/../ProjectSettings", null)]
    [TestCase("C:/Windows", null)]
    [TestCase("Packages/x", null)]
    public void OnlyFoldersUnderAssetsAreTaken(string given, string? expected)
    {
        if (expected is null)
        {
            Assert.Throws<ArgumentException>(() => Package.Names.CleanDestination(given));
        }
        else
        {
            Assert.That(Package.Names.CleanDestination(given), Is.EqualTo(expected));
        }
    }

    [Test]
    public void AHeroFileKeepsItsThreeParts()
    {
        var path = Path.Combine(folder, "x.deadlockhero");
        byte[] numbers = [1, 2, 3, 4, 5];
        Package.HeroFile.Write(path, "{\"a\":1}"u8.ToArray(), numbers, "{\"é\":2}"u8.ToArray());
        var read = Package.HeroFile.Read(File.ReadAllBytes(path));
        Assert.That((read.Gltf.TrimEnd(), read.Manifest.TrimEnd()), Is.EqualTo(("{\"a\":1}", "{\"é\":2}")));
        Assert.That(read.Buffer.Take(5), Is.EqualTo(numbers));
        Assert.Throws<InvalidDataException>(() => Package.HeroFile.Read(File.ReadAllBytes(path)[..^8]));
    }

    [Test]
    public void ReadsNumbersWithTheirStrideAndRefusesWhatIsOutside()
    {
        var bytes = new byte[28];
        for (var i = 0; i < 2; i++)
        {
            BitConverter.TryWriteBytes(bytes.AsSpan(4 + i * 12), 1.5f + i);
            BitConverter.TryWriteBytes(bytes.AsSpan(8 + i * 12), -2f);
            bytes[12 + i * 12] = 255;
            bytes[13 + i * 12] = 51;
        }

        const string Json = """
            {"bufferViews": [{"buffer": 0, "byteOffset": 4, "byteStride": 12, "byteLength": 24}],
             "accessors": [{"bufferView": 0, "componentType": 5126, "count": 2, "type": "VEC2"},
                           {"bufferView": 0, "byteOffset": 8, "componentType": 5121, "normalized": true, "count": 2, "type": "VEC2"},
                           {"bufferView": 0, "componentType": 5126, "count": 9, "type": "VEC2"}]}
            """;
        var gltf = new Package.Gltf(Json, new ArraySegment<byte>(bytes));
        Assert.That(gltf.Floats(0, 2), Is.EqualTo(new[] { 1.5f, -2f, 2.5f, -2f }));
        Assert.That(gltf.Floats(1, 2), Is.EqualTo(new[] { 1f, 0.2f, 1f, 0.2f }).Within(1e-6));
        Assert.That(Assert.Throws<InvalidDataException>(() => gltf.Floats(2, 2))!.Message, Does.Contain("outside the buffer"));
        Assert.That(Assert.Throws<InvalidDataException>(() => new Package.Gltf("""{"extensionsRequired": ["KHR_draco_mesh_compression"]}""", default))!.Message, Does.Contain("draco"));
    }

    /// <summary>The app's client against the package's real listener, over a real connection; only the import is played.</summary>
    [Test]
    public async Task TheAppAndTheListenerUnderstandEachOther()
    {
        var connectionPath = Path.Combine(folder, UnityConnection.FileName);
        File.WriteAllText(Path.Combine(folder, "manifest.json"), ManifestTests.Sample().ToJson());
        File.WriteAllText(Path.Combine(folder, "example.gltf"), "{}");
        var listener = new Package.Listener(connectionPath, new Package.EditorInfo { PluginVersion = "0.1.0", EngineVersion = "6000.7.1f1", Project = "Demo", ProjectFile = folder });
        listener.Start();
        try
        {
            var connection = UnityConnection.Read(connectionPath);
            Assert.That((connection.Project, connection.EngineVersion, connection.ProcessRuns()), Is.EqualTo(("Demo", "6000.7.1f1", true)));
            using var http = new HttpClient();
            Assert.That(Assert.ThrowsAsync<UnityLinkException>(() => new UnityLink(http, connection with { Token = "guess" }).StatusAsync(CancellationToken.None))!.Message, Does.Contain("refused the token"));

            var link = new UnityLink(http, connection);
            Assert.That((await link.StatusAsync(CancellationToken.None)).Queued, Is.Zero);
            var refused = await link.ImportAsync(Path.Combine(folder, "example.gltf"), null, null, CancellationToken.None);
            Assert.That((refused.Imported, refused.Error), Is.EqualTo((false, "Only a manifest.json can be imported, not example.gltf.")));

            var sending = link.ImportAsync(Path.Combine(folder, "manifest.json"), null, null, CancellationToken.None);
            Package.ImportJob? job = null;
            for (var i = 0; i < 200 && (job = listener.Take()) is null; i++)
            {
                await Task.Delay(20);
            }

            Assert.That((job!.Package.HeroName, job.Destination), Is.EqualTo(("Example", UnityLink.DefaultDestination)));
            job.Finish(new Dictionary<string, object>
            {
                ["status"] = "imported", ["hero"] = "Example", ["folder"] = "Assets/DeadlockTools/Example", ["prefab"] = "Assets/DeadlockTools/Example/Example.deadlockhero",
                ["meshes"] = 1, ["animations"] = 1, ["materials"] = 2, ["textures"] = 3, ["render_pipeline"] = "Built-in Render Pipeline", ["updated"] = false, ["seconds"] = 1.5,
                ["warnings"] = new List<string> { "w" },
            });
            var result = await sending;
            Assert.That(result.Describe(), Is.EqualTo("Imported Example in Assets/DeadlockTools/Example: 1 prefab, 1 clip, 2 materials, 3 textures"));
            Assert.That((result.RenderPipeline, result.Seconds, result.Warnings.Single()), Is.EqualTo(("Built-in Render Pipeline", 1.5, "w")));
        }
        finally
        {
            listener.Stop();
        }

        Assert.That(File.Exists(connectionPath), Is.False, "the listener removes its connection file when it stops");
        Assert.That(Assert.Throws<UnityLinkException>(() => UnityConnection.Read(connectionPath))!.Message, Does.Contain("Unity is not listening").And.Contain("unity install"));
    }
}

public class UnityPackageInstallerTests
{
    private string project = "";

    [SetUp]
    public void SetUp() => project = UnityPackageTests.WriteProject(Directory.CreateTempSubdirectory("dt-unity-install-").FullName, "6000.7.1f1");

    [TearDown]
    public void TearDown() => Directory.Delete(project, recursive: true);

    private static string Source() => UnityPackageInstaller.FindPackageSource() ?? throw new AssertionException("unity/tools.deadlock.unity was not found from the test folder");

    [Test]
    public void InstallsReplacesAndTouchesNothingElse()
    {
        var manifest = Path.Combine(project, "Packages", "manifest.json");
        var before = File.ReadAllBytes(manifest);
        Assert.That(UnityPackageInstaller.InstalledVersion(project), Is.Null);
        var target = UnityPackageInstaller.InstallFolder(project);
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "left_over.cs"), "old");

        var result = UnityPackageInstaller.Install(project, Source());

        Assert.Multiple(() =>
        {
            Assert.That(result.Installed, Is.True, result.Message);
            Assert.That(result.Message, Does.Contain(target));
            Assert.That(UnityPackageInstaller.InstalledVersion(project), Is.EqualTo(UnityPackageInstaller.ShippedVersion()).And.Not.Null);
            Assert.That(File.Exists(Path.Combine(target, "Editor", "HeroImporter.cs.meta")), Is.True, "the ids must come along");
            Assert.That(File.Exists(Path.Combine(target, "left_over.cs")), Is.False);
            Assert.That(File.ReadAllBytes(manifest), Is.EqualTo(before), "the project's package list must not be edited");
        });
    }

    [Test]
    public void WhatIsNotAUnity6ProjectIsRefusedWithTheReason()
    {
        Assert.That(UnityPackageInstaller.CheckProject(null), Does.Contain("No Unity project chosen"));
        Assert.That(UnityPackageInstaller.CheckProject(Path.Combine(project, "Gone")), Does.Contain("No folder at"));
        Assert.That(UnityPackageInstaller.CheckProject(Path.Combine(project, "Assets")), Does.Contain("is not a Unity project"));
        Assert.That(UnityPackageInstaller.Install(project, project).Message, Does.Contain("not complete"));
        File.WriteAllText(Path.Combine(project, "ProjectSettings", "ProjectVersion.txt"), "m_EditorVersion: 2022.3.10f1\n");
        Assert.That(UnityPackageInstaller.Install(project, Source()).Message, Does.Contain("2022.3.10f1").And.Contain("needs Unity 6000.0"));
        Assert.That(Directory.Exists(UnityPackageInstaller.InstallFolder(project)), Is.False, "a refused install writes nothing");
    }
}

/// <summary>
/// The package in a real Unity editor, without its window. Set DEADLOCK_TOOLS_UNITY to Unity.exe and
/// DEADLOCK_TOOLS_GAME_DIR to the Deadlock folder: the import needs a real hero. Unity must have a licence.
/// </summary>
[Category("RequiresUnity")]
[Category("RequiresGame")]
[NonParallelizable]
public class UnityPackageTests
{
    private string folder = "";
    private string project = "";
    private string prop = "";
    private string package = "";
    private string painted = "";
    private string gun = "";
    private string editor = "";

    /// <summary>A small project: only the engine modules the package needs, so it opens fast.</summary>
    internal static string WriteProject(string project, string version)
    {
        Directory.CreateDirectory(Path.Combine(project, "Assets"));
        Directory.CreateDirectory(Path.Combine(project, "Packages"));
        Directory.CreateDirectory(Path.Combine(project, "ProjectSettings"));
        File.WriteAllText(Path.Combine(project, "ProjectSettings", "ProjectVersion.txt"), $"m_EditorVersion: {version}\n");
        File.WriteAllText(Path.Combine(project, "Packages", "manifest.json"),
            """{ "dependencies": { "com.unity.modules.animation": "1.0.0", "com.unity.modules.imageconversion": "1.0.0", "com.unity.modules.jsonserialize": "1.0.0" } }""");
        return project;
    }

    [OneTimeSetUp]
    public void ExportAHeroAndMakeAProject()
    {
        editor = Environment.GetEnvironmentVariable("DEADLOCK_TOOLS_UNITY") ?? "";
        var game = Environment.GetEnvironmentVariable("DEADLOCK_TOOLS_GAME_DIR");
        if (editor.Length == 0 || string.IsNullOrEmpty(game))
        {
            Assert.Ignore("Set DEADLOCK_TOOLS_UNITY to Unity.exe and DEADLOCK_TOOLS_GAME_DIR to the Deadlock folder to run the package's tests.");
        }

        Assert.That(File.Exists(editor), Is.True, $"No Unity at {editor}");
        var install = new SteamGameLocator().Validate(game!);
        Assert.That(install.IsSuccess, Is.True, install.Error);

        folder = Directory.CreateTempSubdirectory("dt-unity-").FullName;
        using (var session = GameSession.Open(install.Value!))
        {
            var exporter = new GltfPackageExporter(session, new HeroCatalog(session), new OverridesFile { LastTestedBuild = session.Install.Build });
            package = exporter.Export(new ExportRequest("hero_haze", ["weapon_stand_idle", "weapon_run_n", "jump_ground"], Path.Combine(folder, "exports")),
                new Progress<JobProgress>(), CancellationToken.None).PackageFolder;
            // Lady Geist's hair and arm get their colour from the mesh itself.
            painted = exporter.Export(new ExportRequest("hero_ghost", ["weapon_stand_idle"], Path.Combine(folder, "exports")),
                new Progress<JobProgress>(), CancellationToken.None).PackageFolder;
            prop = PropGameTests.ExportOneWithoutSkeleton(session, exporter, Path.Combine(folder, "exports")).PackageFolder;
            // Cut out of Mina's body mesh.
            gun = exporter.Export(new ExportRequest("heroes_wip/vampirebat/vampirebat#weapon", ["vampirebat_weapon_stand_idle"], Path.Combine(folder, "exports"), Kind: AssetKind.Prop),
                new Progress<JobProgress>(), CancellationToken.None).PackageFolder;
        }

        project = WriteProject(Path.Combine(folder, "DtPackageTest"), FileVersionInfo.GetVersionInfo(editor).ProductVersion?.Split('_')[0] ?? "");
        var installed = UnityPackageInstaller.Install(project, UnityPackageInstaller.FindPackageSource()!);
        Assert.That(installed.Installed, Is.True, installed.Message);
        var tests = Directory.CreateDirectory(Path.Combine(project, "Assets", "Tests")).FullName;
        foreach (var file in Directory.EnumerateFiles(Path.Combine(ArchitectureTests.RepoRoot(), "unity", "tests")))
        {
            File.Copy(file, Path.Combine(tests, Path.GetFileName(file)));
        }
    }

    [OneTimeTearDown]
    public void RemoveTheProject()
    {
        for (var attempt = 0; folder.Length > 0 && Directory.Exists(folder); attempt++)
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 30)
            {
                Thread.Sleep(1000); // Unity's helpers leave a moment after the editor
            }
        }
    }

    private Process Start(string method, string log, params (string Name, string Value)[] environment)
    {
        var start = new ProcessStartInfo(editor) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "-batchmode", "-nographics", "-projectPath", project, "-executeMethod", "DeadlockTools.Unity.Tests.BatchTests." + method, "-logFile", log })
        {
            start.ArgumentList.Add(arg);
        }

        foreach (var (name, value) in environment)
        {
            start.Environment[name] = value;
        }

        return Process.Start(start)!;
    }

    private static string Read(string log)
    {
        using var file = new StreamReader(new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), Encoding.UTF8);
        return file.ReadToEnd();
    }

    [Test]
    [Order(1)]
    public void TheImportedHeroMatchesTheFile()
    {
        var log = Path.Combine(folder, "import.log");
        using var process = Start("Import", log, ("DEADLOCK_TOOLS_UNITY_PACKAGES", $"{package};{painted};{prop};{gun}"));
        Assert.That(process.WaitForExit(TimeSpan.FromMinutes(10)), Is.True, "Unity did not finish");
        var lines = Read(log).Split('\n').Where(static l => l.StartsWith("TEST ", StringComparison.Ordinal) || l.Contains("error CS", StringComparison.Ordinal)).Select(static l => l.TrimEnd()).ToList();
        TestContext.Out.WriteLine(string.Join('\n', lines));
        Assert.That(lines.Where(static l => !l.StartsWith("TEST ok", StringComparison.Ordinal) && !l.StartsWith("TEST note", StringComparison.Ordinal) && !l.StartsWith("TEST result", StringComparison.Ordinal)), Is.Empty);
        Assert.That(lines.Count(static l => l.StartsWith("TEST ok", StringComparison.Ordinal)), Is.EqualTo(9 + 10 + 5 + 9), "every check ran, for the heroes, the prop and the gun");
        Assert.That(process.ExitCode, Is.Zero);
    }

    /// <summary>The app's client and the package's listener, end to end. The second send must update, and keep an edited material.</summary>
    [Test]
    [Order(2)]
    public async Task TheAppSendsAPackageIntoUnity()
    {
        var connectionPath = Path.Combine(folder, "send", UnityConnection.FileName);
        var stop = Path.Combine(folder, "stop");
        var log = Path.Combine(folder, "listen.log");
        using var process = Start("Listen", log, ("DEADLOCK_TOOLS_UNITY_CONNECTION", connectionPath), ("DEADLOCK_TOOLS_UNITY_STOP", stop));
        try
        {
            var waited = Stopwatch.StartNew();
            while (!File.Exists(connectionPath) && !process.HasExited && waited.Elapsed < TimeSpan.FromMinutes(5))
            {
                await Task.Delay(200);
            }

            Assert.That(File.Exists(connectionPath), Is.True, () => "the listener wrote no connection file:\n" + string.Join('\n', Read(log).Split('\n').TakeLast(40)));
            var connection = UnityConnection.Read(connectionPath);
            Assert.That((connection.Project, connection.PluginVersion), Is.EqualTo(("DtPackageTest", UnityPackageInstaller.ShippedVersion()!.ToString())));
            using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            var link = new UnityLink(http, connection);
            Assert.That((await link.StatusAsync(CancellationToken.None)).Project, Is.EqualTo("DtPackageTest"));

            // The first test left the hero in the default folder; this one goes to its own.
            var manifest = Path.Combine(package, PackageManifest.FileName);
            var result = await link.ImportAsync(manifest, "Assets/SentByTheApp", null, CancellationToken.None);
            Assert.That(result.Status, Is.EqualTo("imported"), result.Error);
            Assert.That((result.Hero, result.Folder, result.Animations, result.Updated, result.RenderPipeline),
                Is.EqualTo(("Haze", "Assets/SentByTheApp/Haze", 3, false, "Built-in Render Pipeline")));
            Assert.That((result.Meshes, result.Materials, result.Textures), Is.EqualTo((3, 5, 15)));

            var edited = Directory.EnumerateFiles(Path.Combine(project, "Assets", "SentByTheApp", "Haze", "Materials"), "*.mat").Order(StringComparer.Ordinal).First();
            File.WriteAllText(edited, Regex.Replace(File.ReadAllText(edited), "(- _BumpScale: )1", "${1}0.25"));
            var again = await link.ImportAsync(manifest, "Assets/SentByTheApp", null, CancellationToken.None);
            Assert.That((again.Imported, again.Updated, again.Animations), Is.EqualTo((true, true, 3)), again.Error);
            Assert.That(again.Warnings, Has.One.Contains("changed in the project was kept: " + Path.GetFileNameWithoutExtension(edited)));
            Assert.That(File.ReadAllText(edited), Does.Contain("- _BumpScale: 0.25"));

            File.WriteAllText(stop, "");
            Assert.That(process.WaitForExit(TimeSpan.FromMinutes(1)), Is.True, "Unity did not exit when asked");
            Assert.That(File.Exists(connectionPath), Is.False, "the listener removes its connection file when the editor quits");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }
}
