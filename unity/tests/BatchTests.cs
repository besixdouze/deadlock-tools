// SPDX-License-Identifier: MIT
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace DeadlockTools.Unity.Tests
{
    /// <summary>
    /// Run in a real Unity editor without a window: imports the packages named in DEADLOCK_TOOLS_UNITY_PACKAGES (folders,
    /// split by semicolons) and checks the result against the package's own numbers. The app's RequiresUnity tests copy
    /// this folder into a throwaway project and start it with -executeMethod; see UnityTests.cs. Lines that start with
    /// "TEST " in the log are read back; the exit code is the number of failures.
    /// </summary>
    internal static class BatchTests
    {
        private static int failures;

        public static void Import()
        {
            try
            {
                foreach (var folder in (Environment.GetEnvironmentVariable("DEADLOCK_TOOLS_UNITY_PACKAGES") ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    Check(folder);
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                Report(false, $"{e.GetType().Name}: {e.Message}");
            }

            EditorApplication.Exit(failures);
        }

        /// <summary>Listens until the file in DEADLOCK_TOOLS_UNITY_STOP appears, so the app's own client can send to it.</summary>
        public static void Listen()
        {
            var stop = Environment.GetEnvironmentVariable("DEADLOCK_TOOLS_UNITY_STOP");
            Jobs.StartListening(Environment.GetEnvironmentVariable("DEADLOCK_TOOLS_UNITY_CONNECTION"));
            EditorApplication.update += () =>
            {
                if (File.Exists(stop))
                {
                    EditorApplication.Exit(0);
                }
            };
        }

        private static void Report(bool passed, string what)
        {
            failures += passed ? 0 : 1;
            Console.WriteLine($"TEST {(passed ? "ok  " : "FAIL")} {what}");
        }

        private static void Check(string folder)
        {
            var package = PackageManifest.Load(Path.Combine(folder, PackageManifest.FileName));
            var result = HeroImport.Run(package, Names.DefaultDestination);
            Console.WriteLine("TEST result " + Json.Write(result));
            var hero = package.HeroName;
            var path = (string)result["prefab"];
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var gltf = new Gltf(File.ReadAllText(package.GltfPath), new ArraySegment<byte>(
                File.ReadAllBytes(Path.Combine(folder, Gltf.BufferUri(File.ReadAllText(package.GltfPath))))));

            if (gltf.Skins.Count == 0)
            {
                CheckStatic(hero, package, prefab, gltf);
                return;
            }

            Report((int)result["animations"] == package.Clips.Count, $"{hero}: {result["animations"]} of {package.Clips.Count} clips");
            var renderers = prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            Report(renderers.Length == package.Meshes.Count, $"{hero}: {renderers.Length} of {package.Meshes.Count} skinned meshes");
            Report(renderers.All(r => r.bones.Length > 0 && r.bones.All(b => b != null)), $"{hero}: every mesh is bound to its bones");
            Report(renderers.All(r => r.sharedMaterials.All(m => m != null)), $"{hero}: every part has its material");
            Report(renderers.All(r => r.sharedMaterials.All(m => !m.shader.name.Contains("Error"))), $"{hero}: shaders are {string.Join(", ", renderers.SelectMany(r => r.sharedMaterials).Select(m => m.shader.name).Distinct())}");

            var animator = prefab.GetComponent<Animator>();
            Report(animator.avatar != null && animator.avatar.isValid && !animator.avatar.isHuman, $"{hero}: the avatar is a valid Generic one");
            CheckRestPose(hero, prefab, gltf, renderers);
            CheckMotion(hero, path, gltf, package);
            CheckTangents(hero, renderers);
            CheckPaint(hero, renderers);
        }

        /// <summary>
        /// Hair, skin or metal coloured on the mesh itself: the mesh must carry the colours and the shader must show them, or
        /// the part is white. This project has no render pipeline of its own, so both are the built-in one's.
        /// </summary>
        private static void CheckPaint(string hero, SkinnedMeshRenderer[] renderers)
        {
            var painted = renderers.Where(r => r.sharedMesh.colors.Length > 0).ToList();
            if (painted.Count == 0)
            {
                return;
            }

            var bad = new List<string>();
            foreach (var renderer in painted)
            {
                var colors = renderer.sharedMesh.colors;
                for (var i = 0; i < renderer.sharedMaterials.Length; i++)
                {
                    var shows = renderer.sharedMaterials[i].shader.name == "Particles/Standard Surface";
                    if (shows != renderer.sharedMesh.GetTriangles(i).Any(corner => colors[corner] != Color.white))
                    {
                        bad.Add(renderer.sharedMaterials[i].name);
                    }
                }
            }

            Report(bad.Count == 0, $"{hero}: {painted.Count} meshes with painted colours, shown by their materials{(bad.Count == 0 ? "" : ", but not " + string.Join(", ", bad))}");
        }

        /// <summary>A prop without a skeleton: plain renderers, and nothing that would try to animate it.</summary>
        private static void CheckStatic(string prop, PackageManifest package, GameObject prefab, Gltf gltf)
        {
            var renderers = prefab.GetComponentsInChildren<MeshRenderer>(true);
            Report(renderers.Length == package.Meshes.Count, $"{prop}: {renderers.Length} of {package.Meshes.Count} plain meshes");
            Report(prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true).Length == 0 && prefab.GetComponent<Animator>() == null, $"{prop}: no skinned mesh and no animator");
            Report(renderers.All(r => r.sharedMaterials.All(m => m != null && !m.shader.name.Contains("Error"))), $"{prop}: every part has its material");
            var tall = renderers.Max(r => r.GetComponent<MeshFilter>().sharedMesh.bounds.max.y);
            var file = gltf.Meshes.SelectMany(m => Gltf.Items(m, "primitives")).Max(p => Highest(gltf, p));
            Report(Mathf.Abs(tall - file) < 0.002f, $"{prop}: its top is at {tall:0.00} m, as in the file");
            Report(renderers.All(r => r.GetComponent<MeshFilter>().sharedMesh.normals.All(n => n.sqrMagnitude > 0.9f)), $"{prop}: it has the game's normals");
        }

        private static float Highest(Gltf gltf, Dictionary<string, object> part)
        {
            var positions = gltf.Floats(Gltf.Int(Gltf.Child(part, "attributes"), "POSITION", -1), 3);
            return Enumerable.Range(0, positions.Length / 3).Max(i => positions[i * 3 + 1]);
        }

        /// <summary>
        /// Skins the mesh by hand with the bones where the file puts them: every vertex must land where the file has it.
        /// This fails if the bind poses, the mirroring or the weights are wrong.
        /// </summary>
        private static void CheckRestPose(string hero, GameObject prefab, Gltf gltf, SkinnedMeshRenderer[] renderers)
        {
            var copy = UnityEngine.Object.Instantiate(prefab);
            try
            {
                var byPath = copy.GetComponentsInChildren<Transform>(true).ToDictionary(t => AnimationUtility.CalculateTransformPath(t, copy.transform));
                // Back to the file's own pose: the prefab may stand in the start clip.
                void Pose(int index, string parent)
                {
                    var node = gltf.Nodes[index];
                    var at = (parent.Length == 0 ? "" : parent + "/") + Gltf.Text(node, "name").Replace('/', '_');
                    var t = Gltf.Floats(node, "translation", 0, 0, 0);
                    var r = Gltf.Floats(node, "rotation", 0, 0, 0, 1);
                    byPath[at].localPosition = new Vector3(-t[0], t[1], t[2]);
                    byPath[at].localRotation = new Quaternion(r[0], -r[1], -r[2], r[3]);
                    foreach (var child in Gltf.Ints(node, "children"))
                    {
                        Pose(child, at);
                    }
                }

                foreach (var node in gltf.SceneNodes())
                {
                    Pose(node, "");
                }

                var worst = 0f;
                foreach (var renderer in copy.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    var baked = new Mesh();
                    renderer.gameObject.SetActive(true);
                    renderer.BakeMesh(baked);
                    var rest = renderer.sharedMesh.vertices;
                    var moved = baked.vertices;
                    for (var i = 0; i < rest.Length; i += 7)
                    {
                        worst = Mathf.Max(worst, (rest[i] - moved[i]).magnitude);
                    }
                }

                var box = renderers.Select(r => r.sharedMesh.bounds).Aggregate((a, b) => { a.Encapsulate(b); return a; });
                Report(worst < 0.002f, $"{hero}: skinned in the rest pose, no vertex is off by more than {worst * 1000:0.00} mm; {box.size.y:0.00} m tall");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(copy);
            }
        }

        /// <summary>Plays clips and compares every bone with the file's own keys, at the first, middle and last key.</summary>
        private static void CheckMotion(string hero, string path, Gltf gltf, PackageManifest package)
        {
            var clips = AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>().ToDictionary(c => c.name);
            var names = Names.Clips(package.Clips);
            var copy = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            var worst = 0f;
            var turn = 0f;
            var where = "";
            var compared = 0;
            try
            {
                var bones = copy.GetComponentsInChildren<Transform>(true).Where(t => t != copy.transform).ToLookup(t => t.name);
                foreach (var entry in gltf.Animations.Where((_, i) => i % 9 == 0))
                {
                    var name = Gltf.Text(entry, "name");
                    var clip = clips[names[name]];
                    var samplers = Gltf.Items(entry, "samplers");
                    foreach (var part in new[] { 0f, 0.5f, 1f })
                    {
                        float at = 0;
                        foreach (var channel in Gltf.Items(entry, "channels"))
                        {
                            var times = gltf.Floats(Gltf.Int(samplers[Gltf.Int(channel, "sampler", -1)], "input", -1), 1);
                            at = Mathf.Max(at, times[Mathf.RoundToInt((times.Length - 1) * part)]);
                        }

                        // Unity wraps the end of a repeating clip to its start.
                        var settings = AnimationUtility.GetAnimationClipSettings(clip);
                        if (settings.loopTime && part == 1)
                        {
                            continue;
                        }

                        clip.SampleAnimation(copy, at);
                        foreach (var channel in Gltf.Items(entry, "channels"))
                        {
                            var target = Gltf.Child(channel, "target");
                            var bone = bones[Gltf.Text(gltf.Nodes[Gltf.Int(target, "node", -1)], "name").Replace('/', '_')].First();
                            var sampler = samplers[Gltf.Int(channel, "sampler", -1)];
                            var times = gltf.Floats(Gltf.Int(sampler, "input", -1), 1);
                            var key = Array.FindIndex(times, t => Mathf.Abs(t - at) < 1e-4f);
                            if (key < 0 && times.Length > 1)
                            {
                                continue;
                            }

                            key = Mathf.Max(key, 0);
                            compared++;
                            if (Gltf.Text(target, "path") == "translation")
                            {
                                var v = gltf.Floats(Gltf.Int(sampler, "output", -1), 3);
                                var off = (bone.localPosition - new Vector3(-v[key * 3], v[key * 3 + 1], v[key * 3 + 2])).magnitude;
                                if (off > worst)
                                {
                                    worst = off;
                                    where = $"{name} {bone.name} at {at:0.000} s";
                                }
                            }
                            else if (Gltf.Text(target, "path") == "rotation")
                            {
                                var v = gltf.Floats(Gltf.Int(sampler, "output", -1), 4);
                                turn = Mathf.Max(turn, Quaternion.Angle(bone.localRotation, new Quaternion(v[key * 4], -v[key * 4 + 1], -v[key * 4 + 2], v[key * 4 + 3])));
                            }
                        }
                    }
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(copy);
            }

            var loops = clips.Values.Where(c => AnimationUtility.GetAnimationClipSettings(c).loopTime).Select(c => c.name).ToList();
            Report(compared > 0 && worst < 0.001f && turn < 0.2f, $"{hero}: {compared} bone keys played back; at most {worst * 1000:0.00} mm and {turn:0.00} degrees off{(worst >= 0.001f ? " in " + where : "")}");
            Console.WriteLine($"TEST note {hero}: {loops.Count} of {clips.Count} clips repeat: {string.Join(", ", loops.Take(14))}");
        }

        /// <summary>
        /// Unity lights a normal map with green pointing up the image. So on each triangle the cross product of normal and
        /// tangent, times the sign, must run the way the texture's V grows. Seams and mirrored slivers miss; a wrong sign
        /// in the file or a forgotten mirror would miss nearly everywhere.
        /// </summary>
        private static void CheckTangents(string hero, SkinnedMeshRenderer[] renderers)
        {
            var right = 0;
            var all = 0;
            foreach (var mesh in renderers.Select(r => r.sharedMesh))
            {
                var (p, uv, n, t) = (mesh.vertices, mesh.uv, mesh.normals, mesh.tangents);
                var corners = mesh.triangles;
                for (var i = 0; i + 2 < corners.Length; i += 15)
                {
                    var (a, b, c) = (corners[i], corners[i + 1], corners[i + 2]);
                    var (u1, u2) = (uv[b] - uv[a], uv[c] - uv[a]);
                    var area = u1.x * u2.y - u2.x * u1.y;
                    if (Mathf.Abs(area) < 1e-9f)
                    {
                        continue;
                    }

                    var up = ((p[c] - p[a]) * u1.x - (p[b] - p[a]) * u2.x) / area;
                    all++;
                    right += Vector3.Dot(Vector3.Cross(n[a], t[a]) * t[a].w, up) > 0 ? 1 : 0;
                }
            }

            Report(all > 0 && right > all * 0.9f, $"{hero}: bumps point the right way on {right} of {all} triangles");
        }
    }
}
