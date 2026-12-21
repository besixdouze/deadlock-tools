using DeadlockTools.Core;
using DeadlockTools.Core.Settings;
using DeadlockTools.Core.Updates;
using NUnit.Framework;

namespace DeadlockTools.Tests;

public class UpdateSourceTests
{
    private const string Repo = "https://github.com/owner/app";

    [Test]
    public void NothingConfiguredMeansTheRepositorysReleases()
    {
        var source = UpdateSource.Resolve(null, Repo + "/", out var problem);

        Assert.That(source, Is.EqualTo(new UpdateSource(UpdateSourceKind.GitHubReleases, Repo)));
        Assert.That(problem, Is.Null);
    }

    [TestCase("https://github.com/someone/fork", UpdateSourceKind.GitHubReleases, "https://github.com/someone/fork")]
    [TestCase("https://github.com/someone/fork/", UpdateSourceKind.GitHubReleases, "https://github.com/someone/fork")]
    [TestCase("https://example.com/releases/", UpdateSourceKind.WebFeed, "https://example.com/releases/")]
    [TestCase("http://localhost:8000/feed", UpdateSourceKind.WebFeed, "http://localhost:8000/feed")]
    [TestCase(@"D:\releases", UpdateSourceKind.Folder, @"D:\releases")]
    [TestCase(@"\\server\share\releases", UpdateSourceKind.Folder, @"\\server\share\releases")]
    public void AcceptsGitHubFeedsAndFolders(string configured, UpdateSourceKind kind, string location)
    {
        var source = UpdateSource.Resolve(configured, Repo, out var problem);

        Assert.That(source, Is.EqualTo(new UpdateSource(kind, location)));
        Assert.That(problem, Is.Null);
    }

    [TestCase("http://example.com/feed")]
    [TestCase("releases")]
    [TestCase("ftp://example.com/feed")]
    public void RefusesPlainHttpAndRelativePathsAndFallsBack(string configured)
    {
        var source = UpdateSource.Resolve(configured, Repo, out var problem);

        Assert.That(source.Kind, Is.EqualTo(UpdateSourceKind.GitHubReleases));
        Assert.That(problem, Does.Contain(UpdateSource.Variable));
    }

    /// <summary>The installer empties %LOCALAPPDATA%\PackId; the settings, index and logs must not be in it.</summary>
    [Test]
    public void TheInstallFolderIsNeverTheDataFolder()
    {
        Assert.That(Branding.PackId, Is.Not.Empty);
        Assert.That(Branding.PackId, Is.Not.EqualTo(Branding.DataFolderName).IgnoreCase);
    }

    [Test]
    public void OlderSettingsFilesCheckForUpdates()
    {
        var file = Path.Combine(Path.GetTempPath(), $"dt-settings-{Guid.NewGuid():N}.json");
        File.WriteAllText(file, """{ "FirstRunDone": true }""");
        try
        {
            Assert.That(AppSettings.Load(file, out _).CheckForUpdates, Is.True);
        }
        finally
        {
            File.Delete(file);
        }
    }
}
