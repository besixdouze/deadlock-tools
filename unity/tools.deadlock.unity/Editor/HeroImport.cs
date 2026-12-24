// SPDX-License-Identifier: MIT
#nullable disable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace DeadlockTools.Unity
{
    /// <summary>The package did not become assets. The message says why, in plain words.</summary>
    internal sealed class ImportException : Exception
    {
        public ImportException(string message) : base(message)
        {
        }
    }

    /// <summary>Brings one checked package into the project and reports what arrived. Main thread only.</summary>
    internal static class HeroImport
    {
        private const int MaxNamed = 5;

        /// <summary>Returns the result the app shows; throws <see cref="ImportException"/>.</summary>
        public static Dictionary<string, object> Run(PackageManifest package, string destination)
        {
            var clock = Stopwatch.StartNew();
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                throw new ImportException("Unity is in Play mode. Stop it, then send the hero again.");
            }

            if (package.Kind == "map")
            {
                throw new ImportException($"{package.HeroName} is a whole map. Maps go to Blender; this package takes heroes and props.");
            }

            var hero = Names.Hero(package);
            var folder = $"{destination}/{hero}";
            var asset = $"{folder}/{hero}.{Branding.HeroExtension}";
            var updated = File.Exists(asset);
            var before = ClipNames(asset);

            HeroMaterials materials;
            try
            {
                var json = File.ReadAllBytes(package.GltfPath);
                var text = Encoding.UTF8.GetString(json);
                var packageFolder = Path.GetDirectoryName(package.ManifestPath);
                var buffer = File.ReadAllBytes(PackageManifest.Inside(packageFolder, Gltf.BufferUri(text)));

                Directory.CreateDirectory(folder);
                materials = new HeroMaterials(new Gltf(text, new ArraySegment<byte>(buffer)), packageFolder, folder);
                materials.Import();
                HeroFile.Write(asset, json, buffer, File.ReadAllBytes(package.ManifestPath));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is InvalidDataException || e is FormatException || e is ManifestException)
            {
                throw new ImportException(e.Message);
            }

            AssetDatabase.ImportAsset(asset, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(asset);
            if (prefab == null)
            {
                throw new ImportException($"Unity made no prefab from {asset}. The Console says why.");
            }

            var clips = ClipNames(asset);
            var renderers = prefab.GetComponentsInChildren<Renderer>(true);
            var warnings = new List<string>();
            var missing = package.Clips.Count - clips.Count;
            if (missing > 0)
            {
                warnings.Add($"{missing} of {package.Clips.Count} clips did not become animation clips. The Console names them.");
            }

            var gone = before.Except(clips).ToList();
            if (gone.Count > 0)
            {
                warnings.Add($"{Count(gone.Count, "clip")} from the last time {(gone.Count == 1 ? "is" : "are")} not in this package and left the project: {Few(gone)}.");
            }

            if (materials.Kept.Count > 0)
            {
                warnings.Add($"{Count(materials.Kept.Count, "material")} changed in the project {(materials.Kept.Count == 1 ? "was" : "were")} kept: {Few(materials.Kept)}. Delete a material and send again to get the game's.");
            }

            if (materials.OneSided.Count > 0)
            {
                warnings.Add($"{Count(materials.OneSided.Count, "two-sided material")} {(materials.OneSided.Count == 1 ? "shows" : "show")} only the front, because the Built-in pipeline's Standard shader has no two-sided switch: {Few(materials.OneSided)}. URP and HDRP show both sides.");
            }

            var painted = renderers.Where(r => MeshOf(r).colors32.Length > 0).Select(r => r.name).ToList();
            if (painted.Count > 0)
            {
                warnings.Add($"{Count(painted.Count, "mesh", "meshes")} {(painted.Count == 1 ? "has" : "have")} colours painted on the vertices, which Unity's Lit shader does not show: {Few(painted)}.");
            }

            return new Dictionary<string, object>
            {
                ["status"] = "imported",
                ["hero"] = package.HeroName,
                ["folder"] = folder,
                ["prefab"] = asset,
                ["meshes"] = renderers.Length,
                ["animations"] = clips.Count,
                ["materials"] = materials.Count,
                ["textures"] = materials.Textures,
                ["render_pipeline"] = materials.PipelineName,
                ["updated"] = updated,
                ["seconds"] = Math.Round(clock.Elapsed.TotalSeconds, 2),
                ["warnings"] = warnings,
            };
        }

        private static Mesh MeshOf(Renderer renderer) =>
            renderer is SkinnedMeshRenderer skinned ? skinned.sharedMesh : renderer.GetComponent<MeshFilter>().sharedMesh;

        private static List<string> ClipNames(string asset) =>
            AssetDatabase.LoadAllAssetsAtPath(asset).OfType<AnimationClip>().Select(clip => clip.name).ToList();

        private static string Count(int n, string one, string many = null) => n == 1 ? $"1 {one}" : $"{n} {many ?? one + "s"}";

        private static string Few(List<string> names) => string.Join(", ", names.Take(MaxNamed)) + (names.Count > MaxNamed ? " and others" : "");
    }
}
