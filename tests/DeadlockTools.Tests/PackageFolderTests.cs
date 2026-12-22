using DeadlockTools.Core.Export;
using NUnit.Framework;

namespace DeadlockTools.Tests;

/// <summary>Replacing an earlier export must never leave it half deleted, whatever holds the folder open.</summary>
public class PackageFolderTests
{
    private string folder = "";
    private string final = "";

    [SetUp]
    public void SetUp()
    {
        folder = Directory.CreateTempSubdirectory("dt-package-folders-").FullName;
        final = Path.Combine(folder, "Haze_6916");
    }

    [TearDown]
    public void TearDown() => DeadlockTools.Core.FolderTree.Delete(folder);

    private string Package(string name, string marker)
    {
        var path = Path.Combine(folder, name);
        Directory.CreateDirectory(Path.Combine(path, "extra_textures"));
        File.WriteAllText(Path.Combine(path, PackageManifest.FileName), marker);
        File.WriteAllText(Path.Combine(path, "extra_textures", "a.png"), marker);
        return path;
    }

    private string[] Left() => [.. Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName).Order()!];

    [Test]
    public void TheFirstExportIsMovedIntoPlace()
    {
        var work = Package(".Haze_6916.partial-1", "new");

        Assert.That(PackageFolders.Replace(work, final), Is.Null);

        Assert.That(Left(), Is.EqualTo(new[] { "Haze_6916" }));
        Assert.That(File.ReadAllText(Path.Combine(final, "extra_textures", "a.png")), Is.EqualTo("new"));
    }

    [Test]
    public void AnEarlierPackageIsReplacedWhole()
    {
        Package("Haze_6916", "old");
        File.WriteAllText(Path.Combine(final, "only_in_the_old_one.bin"), "old");
        var work = Package(".Haze_6916.partial-1", "new");

        Assert.That(PackageFolders.Replace(work, final), Is.Null);

        Assert.That(Left(), Is.EqualTo(new[] { "Haze_6916" }), "nothing of the earlier package stays behind");
        Assert.That(File.ReadAllText(Path.Combine(final, PackageManifest.FileName)), Is.EqualTo("new"));
        Assert.That(File.Exists(Path.Combine(final, "only_in_the_old_one.bin")), Is.False);
    }

    /// <summary>What a sync client did to a real export: it held a folder of the earlier package open.</summary>
    [Test]
    public void AnEarlierPackageInUseStaysCompleteAndTheErrorSaysWhy()
    {
        Package("Haze_6916", "old");
        var work = Package(".Haze_6916.partial-1", "new");

        using (File.Open(Path.Combine(final, "extra_textures", "a.png"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var error = Assert.Throws<IOException>(() => PackageFolders.Replace(work, final))!;
            Assert.That(error.Message, Does.Contain("in use by another program").And.Contain("left as it was").And.Contain(final));
        }

        Assert.Multiple(() =>
        {
            Assert.That(File.ReadAllText(Path.Combine(final, PackageManifest.FileName)), Is.EqualTo("old"));
            Assert.That(File.ReadAllText(Path.Combine(final, "extra_textures", "a.png")), Is.EqualTo("old"));
            Assert.That(Directory.Exists(work), Is.True, "the caller removes its own work folder");
            Assert.That(Left(), Is.EqualTo(new[] { ".Haze_6916.partial-1", "Haze_6916" }));
        });
    }

    /// <summary>
    /// OneDrive marks the folders it syncs read-only, and Windows does not remove a read-only folder. This is what
    /// stopped a real export halfway: the earlier package's files were gone, its folders were not.
    /// </summary>
    [Test]
    public void AnEarlierPackageWithReadOnlyFoldersAndFilesIsReplacedWhole()
    {
        Package("Haze_6916", "old");
        new DirectoryInfo(Path.Combine(final, "extra_textures")).Attributes |= FileAttributes.ReadOnly;
        new DirectoryInfo(final).Attributes |= FileAttributes.ReadOnly;
        File.SetAttributes(Path.Combine(final, "extra_textures", "a.png"), FileAttributes.ReadOnly);
        var work = Package(".Haze_6916.partial-1", "new");

        Assert.That(PackageFolders.Replace(work, final), Is.Null);

        Assert.That(Left(), Is.EqualTo(new[] { "Haze_6916" }));
        Assert.That(File.ReadAllText(Path.Combine(final, "extra_textures", "a.png")), Is.EqualTo("new"));
    }

    [Test]
    public void ReadOnlyFoldersAreWhyThePlainDeleteIsNotEnough()
    {
        var path = Package("Lash_6916", "x");
        new DirectoryInfo(Path.Combine(path, "extra_textures")).Attributes |= FileAttributes.ReadOnly;
        File.Delete(Path.Combine(path, "extra_textures", "a.png"));

        Assert.That(() => Directory.Delete(path, recursive: true), Throws.InstanceOf<IOException>().Or.InstanceOf<UnauthorizedAccessException>(),
            "if .NET removes read-only folders by itself one day, FolderTree can become simpler");
        Assert.That(DeadlockTools.Core.FolderTree.TryDelete(path), Is.True);
        Assert.That(Directory.Exists(path), Is.False);
    }

    [Test]
    public void DeletingAFolderDoesNotFollowALinkOutOfIt()
    {
        var outside = Package("Kept_1", "keep");
        File.SetAttributes(Path.Combine(outside, PackageManifest.FileName), FileAttributes.ReadOnly);
        var path = Package("Lash_6916", "x");
        // A junction: unlike a symbolic link, Windows lets any user make one.
        using (var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe")
        {
            ArgumentList = { "/c", "mklink", "/J", Path.Combine(path, "link"), outside },
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
        })!)
        {
            mklink.WaitForExit();
            Assert.That(mklink.ExitCode, Is.Zero, "mklink /J failed");
        }

        Assert.That(File.Exists(Path.Combine(path, "link", PackageManifest.FileName)), Is.True, "the link leads outside");

        Assert.That(DeadlockTools.Core.FolderTree.TryDelete(path), Is.True);

        Assert.That(File.ReadAllText(Path.Combine(outside, PackageManifest.FileName)), Is.EqualTo("keep"));
        Assert.That(File.GetAttributes(Path.Combine(outside, PackageManifest.FileName)).HasFlag(FileAttributes.ReadOnly), Is.True, "nothing outside was touched");
        File.SetAttributes(Path.Combine(outside, PackageManifest.FileName), FileAttributes.Normal);
    }

    [Test]
    public void AFolderThatIsNotAPackageIsLeftAlone()
    {
        Directory.CreateDirectory(final);
        File.WriteAllText(Path.Combine(final, "notes.txt"), "mine");
        var work = Package(".Haze_6916.partial-1", "new");

        Assert.That(Assert.Throws<IOException>(() => PackageFolders.Replace(work, final))!.Message, Does.Contain("is not an export package"));
        Assert.That(File.ReadAllText(Path.Combine(final, "notes.txt")), Is.EqualTo("mine"));
    }

    /// <summary>The state the old file-by-file delete left behind: empty folders and no manifest. It must not block every later export.</summary>
    [Test]
    public void TheEmptyFoldersOfAnInterruptedReplaceAreReplaced()
    {
        Directory.CreateDirectory(Path.Combine(final, "extra_textures"));
        var work = Package(".Haze_6916.partial-1", "new");

        Assert.That(PackageFolders.Replace(work, final), Is.Null);
        Assert.That(File.ReadAllText(Path.Combine(final, PackageManifest.FileName)), Is.EqualTo("new"));
        Assert.That(Left(), Is.EqualTo(new[] { "Haze_6916" }));
    }

    [Test]
    public void WhatAnEarlierReplaceCouldNotRemoveIsRemovedByTheNext()
    {
        Package(".Haze_6916.old-1a2b3c4d", "older");
        Package(".Lash_6916.old-1a2b3c4d", "another hero's");
        var work = Package(".Haze_6916.partial-1", "new");

        Assert.That(PackageFolders.Replace(work, final), Is.Null);
        Assert.That(Left(), Is.EqualTo(new[] { ".Lash_6916.old-1a2b3c4d", "Haze_6916" }));
    }
}
