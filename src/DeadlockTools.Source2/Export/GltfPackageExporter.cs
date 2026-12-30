using System.Diagnostics;
using System.Numerics;
using System.Text.Json.Nodes;
using DeadlockTools.Core;
using DeadlockTools.Core.Clips;
using DeadlockTools.Core.Compatibility;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Export;
using DeadlockTools.Core.Heroes;
using DeadlockTools.Core.Weapons;
using DeadlockTools.Source2.Heroes;
using DeadlockTools.Source2.Maps;
using DeadlockTools.Source2.Models;
using DeadlockTools.Source2.Props;
using DeadlockTools.Source2.Textures;
using DeadlockTools.Source2.Vpk;
using ValveResourceFormat.IO;
using ValveResourceFormat.ResourceTypes;

namespace DeadlockTools.Source2.Export;

/// <summary>
/// Writes an export package: glTF 2.0 with satellite PNGs, the extra NPR textures, manifest.json and report.md.
/// The package is the destination-independent intermediate: Blender reads it today, another importer can later.
/// </summary>
public sealed class GltfPackageExporter(GameSession session, HeroCatalog catalog, OverridesFile? overrides = null, PropCatalog? props = null, MapCatalog? maps = null) : IExportTarget
{
    private readonly PropCatalog props = props ?? new PropCatalog(session, overrides);
    private readonly MapCatalog maps = maps ?? new MapCatalog(session);

    public string Id => "gltf-package";

    public Task<ExportResult> ExportAsync(ExportRequest request, IProgress<JobProgress> progress, CancellationToken ct) =>
        Task.Run(() => Export(request, progress, ct), ct);

    public ExportResult Export(ExportRequest request, IProgress<JobProgress> progress, CancellationToken ct) =>
        Export(request, null, progress, ct);

    /// <param name="loaded">The hero as the catalog already read it, so doctor does not read it twice.</param>
    internal ExportResult Export(ExportRequest request, HeroDetail? loaded, IProgress<JobProgress> progress, CancellationToken ct)
    {
        if (request.Kind == AssetKind.Map)
        {
            return new MapPackageExporter(session, maps, overrides).Export(request, progress, ct);
        }

        var stopwatch = Stopwatch.StartNew();

        progress.Report(new JobProgress(request.Kind == AssetKind.Prop ? "Reading prop" : "Reading hero"));
        var detail = loaded ?? (request.Kind == AssetKind.Prop ? props.Load(request.HeroId, ct) : catalog.Load(request.HeroId, ct));
        var hero = detail.Hero;
        var clips = request.NoClips ? [] : ResolveClips(detail, request.Clips);
        var warnings = new List<string>(detail.Warnings);

        var packageName = PackageFolderName(hero.Name, session.Install.Build);
        Directory.CreateDirectory(request.OutputFolder);
        var finalFolder = Path.Combine(request.OutputFolder, packageName);

        if (Directory.Exists(finalFolder) && !request.Overwrite)
        {
            throw new IOException($"{finalFolder} already exists. Pass --overwrite to replace it.");
        }

        // A cancelled or failed export leaves no folder that looks complete.
        var workFolder = Path.Combine(request.OutputFolder, $".{packageName}.partial-{Guid.NewGuid().ToString("N")[..8]}");
        Directory.CreateDirectory(workFolder);

        try
        {
            var gltfFileName = Path.GetFileNameWithoutExtension(hero.ModelPath!) + ".gltf";
            var gltfPath = Path.Combine(workFolder, gltfFileName);

            List<(string GltfName, string Name, bool VisibleByDefault)> meshEntries;
            using (var model = LoadedModel.Load(session, hero.ModelPath!))
            {
                meshEntries = [.. model.Meshes.Select(static m => (m.GltfName, m.Name, m.VisibleByDefault))];
                RunGltfExport(model, clips, request, detail.OnlyParts, gltfPath, warnings, progress, ct);
            }

            warnings.AddRange(RemovePhysicsFile(gltfPath));

            var gltf = JsonNode.Parse(File.ReadAllText(gltfPath))!;
            if (detail.OnlyParts is { } parts)
            {
                progress.Report(new JobProgress("Cutting it out of the hero"));
                var names = GltfCut.Keep(gltf, workFolder, parts, meshEntries.Select(static m => (m.GltfName, m.Name)));
                meshEntries = [.. meshEntries.Where(m => names.ContainsKey(m.GltfName)).Select(m => (names[m.GltfName], m.Name, true))];
            }

            GltfTangents.UseGltfSign(gltf, workFolder);
            var changed = detail.OnlyParts is not null;
            changed |= GltfColors.UseGameColors(gltf, workFolder, ReadTexture, warnings, ct, out var paint);
            changed |= GltfRepeats.UseGameRepeats(gltf, workFolder, warnings, ct);
            changed |= GltfGlow.UseGameLight(gltf, workFolder, paint, warnings, ct) > 0;
            changed |= GltfSeeThrough.UseGameOpacity(gltf, workFolder, ReadTexture, warnings, ct);
            var animationNames = (gltf["animations"]?.AsArray() ?? []).Select(static a => (string?)a?["name"]).OfType<string>().ToHashSet(StringComparer.Ordinal);
            var meshNames = (gltf["meshes"]?.AsArray() ?? []).Select(static m => (string?)m?["name"]).OfType<string>().ToHashSet(StringComparer.Ordinal);

            foreach (var clip in clips.Where(c => !animationNames.Contains(c.GltfName)))
            {
                warnings.Add($"{FailureKinds.Describe(FailureKind.ExportConversion)}: clip {clip.Path} was requested but is not in the glTF.");
            }

            var exportedClips = clips.Where(c => animationNames.Contains(c.GltfName)).ToList();

            // Blender's glTF importer cuts animation names at 63 bytes and numbers clashes; rename those animations.
            var animationNamesInPackage = ClipNames.FitForBlender(animationNames);
            if (animationNamesInPackage.Any(static kv => kv.Key != kv.Value))
            {
                foreach (var animation in gltf["animations"]!.AsArray())
                {
                    animation!["name"] = animationNamesInPackage[(string)animation["name"]!];
                }

                changed = true;
            }

            if (changed)
            {
                File.WriteAllText(gltfPath, gltf.ToJsonString());
            }

            var materials = WriteExtraTextures(detail, gltf, request.IncludeHiddenMeshes, workFolder, warnings, progress, ct);

            var manifest = BuildManifest(request, detail, exportedClips, animationNamesInPackage, materials, meshEntries, meshNames, gltfFileName, warnings);
            File.WriteAllText(Path.Combine(workFolder, PackageManifest.FileName), manifest.ToJson());
            File.WriteAllText(Path.Combine(workFolder, "report.md"), ReportWriter.Write(manifest, detail, request, stopwatch.Elapsed));

            progress.Report(new JobProgress("Finishing"));
            var leftover = PackageFolders.Replace(workFolder, finalFolder);

            var files = Directory.GetFiles(finalFolder, "*", SearchOption.AllDirectories);
            return new ExportResult(finalFolder, Path.Combine(finalFolder, PackageManifest.FileName), stopwatch.Elapsed,
                files.Sum(static f => new FileInfo(f).Length), files.Length, leftover is null ? manifest.Warnings : [.. manifest.Warnings, leftover]);
        }
        catch
        {
            TryDelete(workFolder);
            throw;
        }
    }

    private GameTexture ReadTexture(string path)
    {
        using var resource = session.LoadCompiled(path);
        return resource.DataBlock is Texture texture
            ? new GameTexture(PngPicture.Decode(texture), texture.Reflectivity.AsVector3())
            : throw new InvalidDataException($"{path} did not load as a texture.");
    }

    private void RunGltfExport(LoadedModel model, IReadOnlyList<ClipInfo> clips, ExportRequest request, IReadOnlyList<WeaponPart>? only, string gltfPath,
        List<string> warnings, IProgress<JobProgress> progress, CancellationToken ct)
    {
        var exporter = new GltfModelExporter(session.Loader)
        {
            ExportAnimations = clips.Count > 0,
            ExportMaterials = true,
            AdaptTextures = true,
            SatelliteImages = true,
            ExportExtras = true,
            ComposeAdditiveAnimations = true,
            ReduceAnimationKeyframes = !request.KeepEveryFrame,
            ProgressReporter = new ForwardingProgress(message =>
            {
                // Messages that describe a problem go into the report as well. Textures export in parallel.
                if (message.StartsWith("glTF animation filter matched no", StringComparison.Ordinal)
                    || message.StartsWith("Skipping", StringComparison.Ordinal))
                {
                    lock (warnings)
                    {
                        warnings.Add(message);
                    }
                }

                progress.Report(new JobProgress(message));
            }),
        };

        // Full glTF names, so a legacy sequence with the same leaf name is never matched.
        foreach (var clip in clips)
        {
            exporter.AnimationFilter.Add(clip.GltfName);
        }

        var wanted = only is not null ? model.Meshes.Where(m => only.Any(p => p.Mesh.Equals(m.Name, StringComparison.OrdinalIgnoreCase)))
            : request.IncludeHiddenMeshes || model.Meshes.All(static m => m.VisibleByDefault) ? []
            : model.Meshes.Where(static m => m.VisibleByDefault);
        foreach (var mesh in wanted)
        {
            exporter.MeshFilter.Add(mesh.Name.Split('.')[^1]);
        }

        try
        {
            exporter.Export(model.Resource, gltfPath, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new AssetFailureException(FailureKind.ExportConversion, model.Path, $"The glTF export of {model.Path} failed: {e.Message}", e);
        }
    }

    /// <summary>The exporter writes collision to *_physics.gltf. It must not go to Blender, so it is removed.</summary>
    private static IEnumerable<string> RemovePhysicsFile(string gltfPath)
    {
        var physicsPath = Path.Combine(Path.GetDirectoryName(gltfPath)!, Path.GetFileNameWithoutExtension(gltfPath) + "_physics.gltf");
        if (!File.Exists(physicsPath))
        {
            yield break;
        }

        var mainUris = ReferencedUris(gltfPath);
        foreach (var uri in ReferencedUris(physicsPath).Where(u => !mainUris.Contains(u)))
        {
            File.Delete(Path.Combine(Path.GetDirectoryName(gltfPath)!, uri));
        }

        File.Delete(physicsPath);
        yield return "The collision model (physics) was left out; it is not needed in Blender.";
    }

    private static HashSet<string> ReferencedUris(string gltfPath)
    {
        var json = JsonNode.Parse(File.ReadAllText(gltfPath))!;
        return [.. new[] { "buffers", "images" }
            .SelectMany(key => json[key]?.AsArray() ?? [])
            .Select(static n => (string?)n?["uri"])
            .OfType<string>()
            .Where(static u => !u.StartsWith("data:", StringComparison.Ordinal))
            .Select(Uri.UnescapeDataString)];
    }

    private List<ManifestMaterial> WriteExtraTextures(HeroDetail detail, JsonNode gltf, bool includeHidden, string workFolder, List<string> warnings, IProgress<JobProgress> progress, CancellationToken ct)
    {
        var gltfMaterials = (gltf["materials"]?.AsArray() ?? []).Select(static m => (string?)m?["name"]).OfType<string>().ToList();
        var result = new List<ManifestMaterial>();
        var loaded = detail.Materials.Where(static m => m.Loaded).ToList();

        for (var i = 0; i < loaded.Count; i++)
        {
            var material = loaded[i];
            progress.Report(new JobProgress("Extra textures", i + 1, loaded.Count));
            var gltfName = MatchGltfMaterial(material.Path, gltfMaterials);
            if (gltfName is null)
            {
                // Expected when only meshes hidden by default use it; anything else means a mesh went missing.
                var users = detail.Meshes.Where(m => m.Materials.Contains(material.Path, StringComparer.OrdinalIgnoreCase)).ToList();
                if (includeHidden || users.Count == 0 || users.Any(static m => m.VisibleByDefault))
                {
                    warnings.Add($"Material {material.Path} is not in the glTF; its meshes may have been left out.");
                }

                continue;
            }

            var extra = ExtraTextureWriter.Write(session, material, workFolder, warnings, ct);

            result.Add(new ManifestMaterial(gltfName, material.Path, material.Shader, extra));
        }

        return result;
    }

    /// <summary>VRF names glTF materials after the vmat file; match on that, ignoring case.</summary>
    private static string? MatchGltfMaterial(string vmatPath, List<string> gltfMaterials)
    {
        var fileName = Path.GetFileNameWithoutExtension(vmatPath);
        return gltfMaterials.FirstOrDefault(n => n.Equals(vmatPath, StringComparison.OrdinalIgnoreCase))
            ?? gltfMaterials.FirstOrDefault(n => n.Equals(fileName, StringComparison.OrdinalIgnoreCase))
            ?? gltfMaterials.FirstOrDefault(n => Path.GetFileNameWithoutExtension(n).Equals(fileName, StringComparison.OrdinalIgnoreCase));
    }

    private PackageManifest BuildManifest(ExportRequest request, HeroDetail detail, List<ClipInfo> clips, Dictionary<string, string> animationNames, List<ManifestMaterial> materials,
        List<(string GltfName, string Name, bool VisibleByDefault)> meshEntries, HashSet<string> gltfMeshNames, string gltfFileName, List<string> warnings)
    {
        var hero = detail.Hero;
        var duplicateLeaves = clips.GroupBy(static c => c.Name, StringComparer.OrdinalIgnoreCase).Where(static g => g.Count() > 1).Select(static g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

        string ActionLabel(ClipInfo c) => $"{hero.Name} | {(duplicateLeaves.Contains(c.Name) ? $"{c.Path.Split('/')[^2]}/{c.Name}" : c.Name)}";
        var actionNames = ClipNames.FitForBlender(clips.Select(ActionLabel), dropFolders: false);
        var manifestClips = clips
            .Select(c => new ManifestClip(animationNames[c.GltfName], actionNames[ActionLabel(c)], c.Path, c.Fps, c.Frames, c.Duration, c.Additive, c.Group, c.Loops))
            .ToList();

        var wholeWeaponMeshes = detail.Weapon.Parts.Where(static p => p.Material is null).Select(static p => p.Mesh).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var meshes = meshEntries
            .Where(m => gltfMeshNames.Contains(m.GltfName))
            .Select(m => new ManifestMesh(m.GltfName, m.Name, m.VisibleByDefault, wholeWeaponMeshes.Contains(m.Name)))
            .ToList();

        var gltfMaterials = materials.Select(static m => m.Name).ToList();
        List<ManifestWeaponPart> InGltf(IReadOnlyList<WeaponPart> found) => [.. found
            .Select(p => (Part: p, Mesh: meshes.FirstOrDefault(m => m.SourceName.Equals(p.Mesh, StringComparison.OrdinalIgnoreCase))))
            .Where(static x => x.Mesh is not null)
            .Select(x => new ManifestWeaponPart(x.Mesh!.GltfName, x.Part.Material is null ? null : MatchGltfMaterial(x.Part.Material, gltfMaterials) ?? x.Part.Material))];

        var parts = InGltf(detail.Weapon.Parts);

        var weapon = new ManifestWeapon(
            [.. parts.Select(static p => p.Mesh).Distinct()],
            parts,
            [.. detail.Weapon.Bones],
            detail.Weapon.Confidence,
            detail.Weapon.Explanation,
            [.. detail.RelatedModels]);

        // Only when parts were found and none of them reached the glTF. A hero whose override says it has no weapon
        // mesh (Infernus, Calico, Drifter) has no parts, and nothing is missing from its package.
        if (detail.Weapon.Parts.Count > 0 && weapon.Meshes.Count == 0)
        {
            warnings.Add("The weapon meshes were detected but are not in the glTF.");
        }

        return new PackageManifest
        {
            AppVersion = Branding.AppVersion,
            GameBuild = session.Install.Build,
            TestedBuild = overrides?.LastTestedBuild,
            Parser = ParserInfo.Description,
            Kind = hero.Kind,
            Hero = new ManifestHero(hero.Id, hero.Name, hero.ModelPath!),
            Gltf = gltfFileName,
            StartClip = StartClip.Choose(clips, catalog.DefaultClipOverride(hero.Id)) is { } start ? animationNames[start.GltfName] : null,
            StartPose = request.StartPose,
            RestPoseWeapon = request.RestPoseWeapon,
            Clips = manifestClips,
            Weapon = weapon,
            HeldItems = InGltf(detail.HeldItems),
            Meshes = meshes,
            Materials = materials,
            Warnings = [.. warnings.Distinct()],
        };
    }

    /// <summary>Matches each requested name to exactly one graph clip, by full path, glTF name or leaf name.</summary>
    internal static List<ClipInfo> ResolveClips(HeroDetail detail, IReadOnlyList<string> requested)
    {
        var available = detail.Clips.Where(static c => c.Loaded).ToList();
        if (requested.Count == 0)
        {
            return available;
        }

        var result = new List<ClipInfo>();
        foreach (var name in requested)
        {
            var matches = available.Where(c =>
                c.Path.Equals(name, StringComparison.OrdinalIgnoreCase)
                || c.GltfName.Equals(name, StringComparison.OrdinalIgnoreCase)
                || c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();

            if (matches.Count == 0)
            {
                throw new AssetFailureException(FailureKind.BrokenRelationship, detail.Hero.ModelPath ?? detail.Hero.Id,
                    $"{detail.Hero.Name} has no clip \"{name}\" in its animation graphs. Run the clips command for the list.");
            }

            if (matches.Count > 1)
            {
                throw new AssetFailureException(FailureKind.BrokenRelationship, detail.Hero.ModelPath ?? detail.Hero.Id,
                    $"\"{name}\" matches {matches.Count} clips; use the full path: {string.Join(", ", matches.Select(static m => m.Path))}");
            }

            if (!result.Contains(matches[0]))
            {
                result.Add(matches[0]);
            }
        }

        return result;
    }

    /// <summary>The folder a package of this hero and game build is written to, e.g. <c>Haze_6916</c>.</summary>
    public static string PackageFolderName(string heroName, int build) => $"{SafeFileName(heroName)}_{build}";

    internal static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string([.. name.Select(ch => invalid.Contains(ch) || ch is ' ' or '&' ? '_' : ch)]);
        while (cleaned.Contains("__", StringComparison.Ordinal))
        {
            cleaned = cleaned.Replace("__", "_", StringComparison.Ordinal);
        }

        return cleaned.Trim('_');
    }

    /// <summary>If it cannot be removed it stays; its name starts with a dot, so it never looks like a finished package.</summary>
    private static void TryDelete(string folder) => FolderTree.TryDelete(folder);

    /// <summary>Reports on the calling thread, unlike Progress&lt;T&gt;, so messages keep their order.</summary>
    private sealed class ForwardingProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }
}
