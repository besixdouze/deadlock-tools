using DeadlockTools.Core.Blender;
using DeadlockTools.Core.Diagnostics;
using NUnit.Framework;

namespace DeadlockTools.Tests;

public class DiagnosticsReportTests
{
    [Test]
    public void TheReportHidesTheUserFolderAndLeavesOutEmptyFacts()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var report = DiagnosticsReport.Build([("Game", "build 1"), ("Blender", null)], [$"WARN 10:00:00 app: {home}\\exports is full"]);
        Assert.Multiple(() =>
        {
            Assert.That(report, Does.Contain("Game: build 1"));
            Assert.That(report, Does.Not.Contain("Blender"));
            Assert.That(report, Does.Contain(@"%USERPROFILE%\exports is full"));
            Assert.That(report, Does.Not.Contain(home));
        });
    }

    [Test]
    public void OnlyTheLatestProblemsGoIn()
    {
        var problems = Enumerable.Range(1, DiagnosticsReport.ProblemLimit + 5).Select(static i => $"problem number {i}.").ToList();
        var report = DiagnosticsReport.Build([], problems);
        Assert.Multiple(() =>
        {
            Assert.That(report, Does.Not.Contain("problem number 5."));
            Assert.That(report, Does.Contain("problem number 6."));
            Assert.That(report, Does.Contain($"problem number {problems.Count}."));
        });
    }
}

public class ShippedAddonTests
{
    [Test]
    public void TheShippedAddonIsNewEnoughForTheOptionsTheAppSends() =>
        Assert.That(AddonInstaller.ShippedVersion(), Is.GreaterThanOrEqualTo(BlenderImportOptions.NeedsAddon));
}
