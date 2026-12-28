// SPDX-License-Identifier: MIT
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace DeadlockTools.Unity
{
    /// <summary>The manifest cannot be imported. The message says what is wrong, in plain words.</summary>
    internal sealed class ManifestException : Exception
    {
        public ManifestException(string message) : base(message)
        {
        }
    }

    internal sealed class PackageClip
    {
        public string GltfName;
        public string ActionName;
        public double Fps;
        public long Frames;
        public bool? Loops;   // missing in packages from before the app wrote it
    }

    internal sealed class PackageMesh
    {
        public string GltfName;
        public bool VisibleByDefault;
        public bool IsWeapon;
    }

    /// <summary>
    /// Reads and checks manifest.json, the contract between the app and this package (schemas/manifest.schema.json).
    /// The listener's thread uses it before anything reaches the editor, so it touches no Unity object. Keys it does not
    /// know are ignored, so a newer app can add optional ones; every problem is listed, not only the first.
    /// </summary>
    internal sealed class PackageManifest
    {
        public const string FileName = "manifest.json";
        public const int SupportedSchema = 1;
        private const long MaxBytes = 8 * 1024 * 1024;

        public string ManifestPath;
        public string GltfPath;
        /// <summary>"hero", "prop" or "map". A prop may have no skeleton and no clips.</summary>
        public string Kind = "hero";
        public string HeroId;
        public string HeroName;
        public string StartClip;
        /// <summary>What the prefab shows: "rest" (the A pose) or "clip" (the start clip's first frame).</summary>
        public string StartPose = "clip";
        /// <summary>The weapon and the held items in the rest pose: "shown" or "hidden".</summary>
        public string RestPoseWeapon = "shown";
        public List<PackageClip> Clips = new List<PackageClip>();
        public List<PackageMesh> Meshes = new List<PackageMesh>();
        /// <summary>glTF names of the meshes that are, as a whole, something the hero carries besides the weapon.</summary>
        public HashSet<string> HeldMeshes = new HashSet<string>();

        public static PackageManifest Load(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                throw new ManifestException("No manifest path given.");
            }

            if (!Path.IsPathRooted(path))
            {
                throw new ManifestException($"The manifest path must be absolute: {path}");
            }

            if (!string.Equals(Path.GetFileName(path), FileName, StringComparison.OrdinalIgnoreCase))
            {
                throw new ManifestException($"Only a {FileName} can be imported, not {Path.GetFileName(path)}.");
            }

            var file = new FileInfo(path);
            if (!file.Exists)
            {
                throw new ManifestException($"No such file: {path}");
            }

            if (file.Length > MaxBytes)
            {
                throw new ManifestException($"{path} is {file.Length} bytes; a manifest is at most {MaxBytes}.");
            }

            string text;
            try
            {
                text = File.ReadAllText(path, Encoding.UTF8);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                throw new ManifestException($"{path} cannot be read: {e.Message}");
            }

            var package = Parse(text, out var gltf);
            package.ManifestPath = Path.GetFullPath(path);
            package.GltfPath = Inside(Path.GetDirectoryName(package.ManifestPath), gltf);
            return package;
        }

        /// <summary>Checks the text alone, without looking for the files it names.</summary>
        public static PackageManifest Parse(string text, out string gltf)
        {
            Dictionary<string, object> data;
            try
            {
                data = Json.Parse(text) as Dictionary<string, object> ?? throw new ManifestException($"{FileName} must hold a JSON object.");
            }
            catch (FormatException e)
            {
                throw new ManifestException($"{FileName} is not readable: {e.Message}");
            }

            data.TryGetValue("schema", out var schema);
            if (!(schema is long number) || number != SupportedSchema)
            {
                var hint = schema is long newer && newer > SupportedSchema ? "install the package that comes with your app again" : "export the hero again";
                throw new ManifestException($"{FileName} has schema {schema ?? "none"}; this package reads schema {SupportedSchema}, so {hint}.");
            }

            var check = new Checker();
            var hero = check.Object(data, "hero", "");
            var package = new PackageManifest
            {
                Kind = check.Text(data, "kind", "", optional: true) ?? "hero",
                HeroId = check.Text(hero, "id", "hero."),
                HeroName = check.Text(hero, "name", "hero."),
                StartClip = check.Text(data, "start_clip", "", optional: true),
                StartPose = check.Text(data, "start_pose", "", optional: true) ?? "clip",
                RestPoseWeapon = check.Text(data, "rest_pose_weapon", "", optional: true) ?? "shown",
            };
            gltf = check.Text(data, "gltf", "");

            var names = new HashSet<string>();
            foreach (var (item, where) in check.Objects(data, "clips"))
            {
                var clip = new PackageClip
                {
                    GltfName = check.Text(item, "gltf_name", where),
                    ActionName = check.Text(item, "action_name", where),
                    Fps = check.Number(item, "fps", where),
                    Frames = (long)check.Number(item, "frames", where),
                    Loops = item.TryGetValue("loops", out var loops) ? loops as bool? : null,
                };
                if (clip.GltfName != null && !names.Add(clip.GltfName))
                {
                    check.Problems.Add($"{where}gltf_name \"{clip.GltfName}\" appears twice.");
                }

                package.Clips.Add(clip);
            }

            if (package.StartClip != null && !names.Contains(package.StartClip))
            {
                check.Problems.Add($"start_clip \"{package.StartClip}\" is not one of the clips.");
            }

            check.OneOf(package.StartPose, "start_pose", "rest", "clip");
            check.OneOf(package.RestPoseWeapon, "rest_pose_weapon", "hidden", "shown");

            foreach (var (item, where) in check.Objects(data, "meshes"))
            {
                package.Meshes.Add(new PackageMesh
                {
                    GltfName = check.Text(item, "gltf_name", where),
                    VisibleByDefault = check.Flag(item, "visible_by_default", where),
                    IsWeapon = check.Flag(item, "is_weapon", where),
                });
            }

            // Missing in packages from before the app wrote it.
            foreach (var (item, where) in check.Objects(data, "held_items", optional: true))
            {
                var mesh = check.Text(item, "mesh", where);
                if (mesh != null && check.Text(item, "material", where, optional: true) == null)
                {
                    package.HeldMeshes.Add(mesh);
                }
            }

            if (check.Problems.Count > 0)
            {
                throw new ManifestException($"{FileName} is not valid: {string.Join(" ", check.Problems)}");
            }

            return package;
        }

        /// <summary>A file the package names must lie in the package's folder: no absolute path, no "..", no link out.</summary>
        public static string Inside(string folder, string relative)
        {
            if (string.IsNullOrEmpty(relative) || Path.IsPathRooted(relative) || relative.Contains(":")
                || relative.Replace('\\', '/').Split('/').Contains(".."))
            {
                throw new ManifestException($"\"{relative}\" must be a file inside the package folder.");
            }

            var path = Path.GetFullPath(Path.Combine(folder, relative));
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                throw new ManifestException($"\"{relative}\" is missing from the package.");
            }

            if ((info.Attributes & FileAttributes.ReparsePoint) != 0 && !IsCloudFile(info.Attributes))
            {
                throw new ManifestException($"\"{relative}\" is a link; the package's files must lie in its folder.");
            }

            return path;
        }

        /// <summary>
        /// OneDrive marks the files it syncs as reparse points too, and the export folder is often in a synced Documents
        /// folder. Those carry one of the recall attributes, or the pinned or unpinned one; a symbolic link has none.
        /// </summary>
        private static bool IsCloudFile(FileAttributes attributes) => ((int)attributes & (0x00040000 | 0x00400000 | 0x00080000 | 0x00100000)) != 0;

        /// <summary>Reads one field and records a problem instead of stopping, so one message lists them all.</summary>
        private sealed class Checker
        {
            public readonly List<string> Problems = new List<string>();

            private object Get(Dictionary<string, object> from, string key, string where, bool optional)
            {
                if (from.TryGetValue(key, out var value) && value != null)
                {
                    return value;
                }

                if (!optional)
                {
                    Problems.Add($"{where}{key} is missing.");
                }

                return null;
            }

            public string Text(Dictionary<string, object> from, string key, string where, bool optional = false)
            {
                var value = Get(from, key, where, optional);
                if (value == null)
                {
                    return null;
                }

                if (!(value is string text) || text.Length == 0 || text.Any(c => c < ' '))
                {
                    Problems.Add($"{where}{key} must be text.");
                    return null;
                }

                return text;
            }

            public double Number(Dictionary<string, object> from, string key, string where)
            {
                var value = Get(from, key, where, false);
                var number = value is long whole ? whole : value is double real ? real : double.NaN;
                if (value != null && !(number > 0))
                {
                    Problems.Add($"{where}{key} must be a number above zero.");
                }

                return number > 0 ? number : 0;
            }

            public bool Flag(Dictionary<string, object> from, string key, string where)
            {
                var value = Get(from, key, where, false);
                if (value != null && !(value is bool))
                {
                    Problems.Add($"{where}{key} must be true or false.");
                }

                return value is true;
            }

            public Dictionary<string, object> Object(Dictionary<string, object> from, string key, string where)
            {
                var value = Get(from, key, where, false);
                if (value != null && !(value is Dictionary<string, object>))
                {
                    Problems.Add($"{where}{key} must be an object.");
                }

                return value as Dictionary<string, object> ?? new Dictionary<string, object>();
            }

            public IEnumerable<(Dictionary<string, object> Item, string Where)> Objects(Dictionary<string, object> from, string key, bool optional = false)
            {
                var value = Get(from, key, "", optional);
                if (!(value is List<object> list))
                {
                    if (value != null)
                    {
                        Problems.Add($"{key} must be a list.");
                    }

                    yield break;
                }

                for (var i = 0; i < list.Count; i++)
                {
                    if (list[i] is Dictionary<string, object> item)
                    {
                        yield return (item, $"{key}[{i}].");
                    }
                    else
                    {
                        Problems.Add($"{key}[{i}] must be an object.");
                    }
                }
            }

            public void OneOf(string value, string key, params string[] allowed)
            {
                if (!allowed.Contains(value))
                {
                    Problems.Add($"{key} \"{value}\" is not one of {string.Join(", ", allowed)}.");
                }
            }
        }
    }
}
