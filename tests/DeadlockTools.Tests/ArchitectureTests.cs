using System.Reflection;
using System.Xml.Linq;
using NUnit.Framework;

namespace DeadlockTools.Tests;

/// <summary>
/// When VRF changes its API, only DeadlockTools.Source2 and DeadlockTools.Viewport may need edits.
/// </summary>
public class ArchitectureTests
{
    private static readonly string[] VrfPackagePrefixes = ["ValveResourceFormat"];

    // VRF and the libraries its public API is built from; the renderer's is built on OpenTK.
    private static readonly string[] VrfAssemblyPrefixes = ["ValveResourceFormat", "ValvePak", "ValveKeyValue", "SharpGLTF", "KeyValues2", "OpenTK"];

    private static readonly string[] ProjectsAllowedToReferenceVrf = ["DeadlockTools.Source2", "DeadlockTools.Viewport"];

    [Test]
    public void OnlySource2AndViewportReferenceVrfPackages()
    {
        var offenders = new List<string>();

        foreach (var project in Directory.EnumerateFiles(RepoRoot(), "*.csproj", SearchOption.AllDirectories))
        {
            if (project.Contains($"{Path.DirectorySeparatorChar}reference{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var name = Path.GetFileNameWithoutExtension(project);
            if (ProjectsAllowedToReferenceVrf.Contains(name))
            {
                continue;
            }

            var packages = XDocument.Load(project).Descendants("PackageReference")
                .Select(static e => (string?)e.Attribute("Include") ?? "");

            offenders.AddRange(packages
                .Where(static p => VrfPackagePrefixes.Any(prefix => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                .Select(p => $"{name} references {p}"));
        }

        Assert.That(offenders, Is.Empty);
    }

    [TestCase("DeadlockTools.Core")]
    [TestCase("deadlock-tools")]
    [TestCase("deadlock-tools-app")]
    public void AssemblyDoesNotLinkVrf(string assemblyName)
    {
        var path = Path.Combine(AppContext.BaseDirectory, assemblyName + ".dll");
        if (!File.Exists(path))
        {
            // The CLI is not referenced by the test project; find its build output instead.
            path = Directory.EnumerateFiles(Path.Combine(RepoRoot(), "src"), assemblyName + ".dll", SearchOption.AllDirectories)
                .FirstOrDefault(p => p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                ?? path;
        }

        Assume.That(File.Exists(path), $"{assemblyName}.dll has not been built");

        Assert.That(MetadataReferences(path).Where(IsVrfAssembly), Is.Empty);
    }

    [TestCase(typeof(DeadlockTools.Source2.SteamGameLocator))]
    [TestCase(typeof(DeadlockTools.Viewport.HeroViewport))]
    public void PublicApiHasNoVrfTypes(Type typeInAssembly)
    {
        var assembly = typeInAssembly.Assembly;
        var offenders = new List<string>();

        foreach (var type in assembly.GetExportedTypes())
        {
            foreach (var used in TypesInPublicSignature(type))
            {
                if (IsVrfType(used))
                {
                    offenders.Add($"{type.FullName} exposes {used.FullName}");
                }
            }
        }

        Assert.That(offenders.Distinct(), Is.Empty);
    }

    private static IEnumerable<Type> TypesInPublicSignature(Type type)
    {
        const BindingFlags Visible = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        if (type.BaseType is { } baseType)
        {
            yield return baseType;
        }

        foreach (var i in type.GetInterfaces())
        {
            yield return i;
        }

        foreach (var field in type.GetFields(Visible | BindingFlags.NonPublic).Where(static f => f.IsPublic || f.IsFamily || f.IsFamilyOrAssembly))
        {
            yield return field.FieldType;
        }

        foreach (var property in type.GetProperties(Visible))
        {
            yield return property.PropertyType;
        }

        foreach (var e in type.GetEvents(Visible))
        {
            if (e.EventHandlerType is { } handler)
            {
                yield return handler;
            }
        }

        var methods = type.GetMethods(Visible | BindingFlags.NonPublic).Where(static m => m.IsPublic || m.IsFamily || m.IsFamilyOrAssembly).Cast<MethodBase>()
            .Concat(type.GetConstructors(Visible | BindingFlags.NonPublic).Where(static c => c.IsPublic || c.IsFamily || c.IsFamilyOrAssembly));

        foreach (var method in methods)
        {
            if (method is MethodInfo info)
            {
                yield return info.ReturnType;
            }

            foreach (var parameter in method.GetParameters())
            {
                yield return parameter.ParameterType;
            }
        }
    }

    private static bool IsVrfType(Type type)
    {
        if (type.HasElementType && type.GetElementType() is { } element)
        {
            return IsVrfType(element);
        }

        if (type.IsGenericType && type.GetGenericArguments().Any(IsVrfType))
        {
            return true;
        }

        return IsVrfAssembly(type.Assembly.GetName().Name ?? "");
    }

    private static bool IsVrfAssembly(string name) =>
        VrfAssemblyPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    private static List<string> MetadataReferences(string path)
    {
        using var stream = File.OpenRead(path);
        using var pe = new System.Reflection.PortableExecutable.PEReader(stream);
        var reader = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
        return [.. reader.AssemblyReferences.Select(h => reader.GetString(reader.GetAssemblyReference(h).Name))];
    }

    internal static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DeadlockTools.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException("DeadlockTools.slnx not found above the test folder");
    }
}
