// SPDX-License-Identifier: MIT
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unity.Collections;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.AssetImporters;
using UnityEngine;
using UnityEngine.Rendering;

namespace DeadlockTools.Unity
{
    /// <summary>
    /// Turns a hero file (HeroFile) into a prefab with its skeleton, skinned meshes, a Generic avatar, one animation clip
    /// per game clip, and an animator controller that plays the start clip. The materials are separate assets beside the
    /// file, so they can be edited; this importer only points at them.
    ///
    /// glTF is right-handed and Unity left-handed, both with Y up and the hero facing +Z: everything is mirrored in X,
    /// which also turns the triangles around. glTF counts texture rows from the top, Unity from the bottom.
    /// </summary>
    // After Unity's own types: the materials must be there first when a whole project is imported afresh.
    [ScriptedImporter(2, Branding.HeroExtension, 2000)]
    internal sealed class HeroImporter : ScriptedImporter
    {
        private const float SamePosition = 0.005f;   // metres
        private const float SameRotation = 2f;       // degrees

        public override void OnImportAsset(AssetImportContext context)
        {
            var file = HeroFile.Read(File.ReadAllBytes(context.assetPath));
            var package = PackageManifest.Parse(file.Manifest, out _);
            var gltf = new Gltf(file.Gltf, file.Buffer);

            var prefab = new GameObject(Path.GetFileNameWithoutExtension(context.assetPath));
            context.AddObjectToAsset("prefab", prefab);
            context.SetMainObject(prefab);

            var nodes = BuildNodes(gltf, prefab.transform);
            BuildMeshes(context, gltf, package, nodes);

            if (gltf.Skins.Count == 0)
            {
                // A crate or a chair: the game gives it no skeleton, so there is nothing to pose or animate.
                return;
            }

            // The avatar holds the rest pose, so it is made before the prefab is posed.
            var avatar = AvatarBuilder.BuildGenericAvatar(prefab, "");
            avatar.name = $"{prefab.name} Avatar";
            context.AddObjectToAsset("avatar", avatar);

            var paths = nodes.Select(node => AnimationUtility.CalculateTransformPath(node, prefab.transform)).ToArray();
            var readable = Names.Clips(package.Clips);
            AnimationClip start = null;
            foreach (var entry in gltf.Animations)
            {
                var name = Gltf.Text(entry, "name");
                var listed = package.Clips.FirstOrDefault(c => c.GltfName == name);
                if (listed == null)
                {
                    context.LogImportWarning($"The animation \"{name}\" is not in the package's manifest and was left out.");
                    continue;
                }

                var isStart = name == package.StartClip;
                var clip = BuildClip(gltf, entry, paths, listed, isStart && package.StartPose == "clip" ? nodes : null);
                clip.name = readable[name];
                context.AddObjectToAsset($"clip {name}", clip);
                start = isStart ? clip : start;
            }

            var animator = prefab.AddComponent<Animator>();
            animator.avatar = avatar;
            if (start != null)
            {
                animator.runtimeAnimatorController = BuildController(context, prefab.name, start);
            }
        }

        private static Transform[] BuildNodes(Gltf gltf, Transform root)
        {
            var made = new Transform[gltf.Nodes.Count];

            void Add(int index, Transform parent, HashSet<string> taken)
            {
                if (index < 0 || index >= made.Length || made[index] != null)
                {
                    throw new InvalidDataException($"The glTF file's node {index} is missing or used twice.");
                }

                var node = gltf.Nodes[index];
                if (node.ContainsKey("matrix"))
                {
                    throw new InvalidDataException("The glTF file has nodes with a matrix, which this package does not read.");
                }

                // Animation finds a bone by its path of names, so two brothers may not share one, nor hold a slash.
                var name = (Gltf.Text(node, "name") ?? $"node_{index}").Replace('/', '_');
                var made1 = new GameObject(Names.Unique(name, taken)).transform;
                made[index] = made1;
                made1.SetParent(parent, false);
                made1.localPosition = Position(Gltf.Floats(node, "translation", 0, 0, 0), 0);
                made1.localRotation = Rotation(Gltf.Floats(node, "rotation", 0, 0, 0, 1), 0);
                made1.localScale = Scale(Gltf.Floats(node, "scale", 1, 1, 1), 0);
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var child in Gltf.Ints(node, "children"))
                {
                    Add(child, made1, names);
                }
            }

            var top = new HashSet<string>(StringComparer.Ordinal);
            foreach (var index in gltf.SceneNodes())
            {
                Add(index, root, top);
            }

            if (made.Any(node => node == null))
            {
                throw new InvalidDataException("The glTF file has nodes outside its scene.");
            }

            return made;
        }

        private void BuildMeshes(AssetImportContext context, Gltf gltf, PackageManifest package, Transform[] nodes)
        {
            var materials = LoadMaterials(context, gltf);
            for (var index = 0; index < nodes.Length; index++)
            {
                var node = gltf.Nodes[index];
                var number = Gltf.Int(node, "mesh", -1);
                if (number < 0)
                {
                    continue;
                }

                var name = nodes[index].name;
                var mesh = new Mesh { name = name };
                var skinNumber = Gltf.Int(node, "skin", -1);
                var used = FillMesh(gltf, gltf.Meshes[number], mesh, out var slots);
                var shared = slots.Select(slot => slot >= 0 && slot < materials.Length ? materials[slot] : null).ToArray();
                context.AddObjectToAsset($"mesh {Gltf.Text(node, "name")}", mesh);

                Renderer renderer;
                if (skinNumber >= 0)
                {
                    var skinned = nodes[index].gameObject.AddComponent<SkinnedMeshRenderer>();
                    Bind(gltf, gltf.Skins[skinNumber], mesh, skinned, nodes, used);
                    renderer = skinned;
                }
                else
                {
                    nodes[index].gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
                    renderer = nodes[index].gameObject.AddComponent<MeshRenderer>();
                }

                renderer.sharedMaterials = shared;
                var listed = package.Meshes.FirstOrDefault(m => m.GltfName == Gltf.Text(node, "name"));
                if (listed != null)
                {
                    // Parts the game hides by default come along switched off.
                    nodes[index].gameObject.SetActive(listed.VisibleByDefault);
                    renderer.enabled = !((listed.IsWeapon || package.HeldMeshes.Contains(listed.GltfName)) && package.StartPose == "rest" && package.RestPoseWeapon == "hidden");
                }
            }
        }

        /// <summary>Fills the mesh, one submesh per material. Returns which joints move at least one vertex.</summary>
        private static HashSet<int> FillMesh(Gltf gltf, Dictionary<string, object> from, Mesh mesh, out List<int> slots)
        {
            var positions = new List<Vector3>();
            var normals = new List<Vector3>();
            var tangents = new List<Vector4>();
            var uvs = new List<Vector2>();
            var colors = new List<Color>();
            var influences = new List<BoneWeight1>();
            var perVertex = new List<byte>();
            var used = new HashSet<int>();
            var starts = new Dictionary<int, int>();   // the parts of a mesh often share their vertices
            var triangles = new List<int[]>();
            slots = new List<int>();

            foreach (var part in Gltf.Items(from, "primitives"))
            {
                if (Gltf.Int(part, "mode", 4) != 4)
                {
                    throw new InvalidDataException($"The mesh \"{Gltf.Text(from, "name")}\" is not made of triangles.");
                }

                var attributes = Gltf.Child(part, "attributes") ?? new Dictionary<string, object>();
                var where = Gltf.Int(attributes, "POSITION", -1);
                if (!starts.TryGetValue(where, out var start))
                {
                    start = positions.Count;
                    starts[where] = start;
                    var count = gltf.Count(where);
                    var p = gltf.Floats(where, 3);
                    var n = Optional(gltf, attributes, "NORMAL", 3);
                    var t = Optional(gltf, attributes, "TANGENT", 4);
                    var uv = Optional(gltf, attributes, "TEXCOORD_0", 2);
                    var color = Optional(gltf, attributes, "COLOR_0", 4);
                    for (var i = 0; i < count; i++)
                    {
                        positions.Add(Position(p, i * 3));
                        normals.Add(n == null ? Vector3.zero : Position(n, i * 3));
                        // Mirroring turns the cross product of normal and tangent around, so the sign turns too.
                        tangents.Add(t == null ? Vector4.zero : new Vector4(-t[i * 4], t[i * 4 + 1], t[i * 4 + 2], -t[i * 4 + 3]));
                        uvs.Add(uv == null ? Vector2.zero : new Vector2(uv[i * 2], 1 - uv[i * 2 + 1]));
                        colors.Add(color == null ? Color.white : new Color(color[i * 4], color[i * 4 + 1], color[i * 4 + 2], color[i * 4 + 3]));
                    }

                    ReadWeights(gltf, attributes, count, influences, perVertex, used);
                }

                var corners = part.ContainsKey("indices") ? gltf.Wholes(Gltf.Int(part, "indices", -1), 1) : Enumerable.Range(0, gltf.Count(where)).ToArray();
                for (var i = 0; i + 2 < corners.Length; i += 3)
                {
                    (corners[i], corners[i + 1], corners[i + 2]) = (corners[i] + start, corners[i + 2] + start, corners[i + 1] + start);
                }

                triangles.Add(corners);
                slots.Add(Gltf.Int(part, "material", -1));
            }

            mesh.indexFormat = positions.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.SetVertices(positions);
            mesh.SetNormals(normals);
            mesh.SetTangents(tangents);
            mesh.SetUVs(0, uvs);
            if (colors.Any(c => c != Color.white))
            {
                // The file holds light, and shaders use a mesh's colours as they are.
                if (PlayerSettings.colorSpace == ColorSpace.Gamma)
                {
                    colors = colors.ConvertAll(c => c.gamma);
                }

                mesh.SetColors(colors);
            }

            mesh.subMeshCount = triangles.Count;
            for (var i = 0; i < triangles.Count; i++)
            {
                mesh.SetTriangles(triangles[i], i, false);
            }

            mesh.RecalculateBounds();
            if (influences.Count > 0)
            {
                using var counts = new NativeArray<byte>(perVertex.ToArray(), Allocator.Temp);
                using var weights = new NativeArray<BoneWeight1>(influences.ToArray(), Allocator.Temp);
                mesh.SetBoneWeights(counts, weights);
            }

            return used;
        }

        private static float[] Optional(Gltf gltf, Dictionary<string, object> attributes, string name, int components)
        {
            var accessor = Gltf.Int(attributes, name, -1);
            return accessor < 0 ? null : gltf.Floats(accessor, components);
        }

        private static void ReadWeights(Gltf gltf, Dictionary<string, object> attributes, int count, List<BoneWeight1> influences, List<byte> perVertex, HashSet<int> used)
        {
            var sets = new List<(int[] Joints, float[] Weights)>();
            for (var set = 0; attributes.ContainsKey($"JOINTS_{set}") && attributes.ContainsKey($"WEIGHTS_{set}"); set++)
            {
                sets.Add((gltf.Wholes(Gltf.Int(attributes, $"JOINTS_{set}", -1), 4), gltf.Floats(Gltf.Int(attributes, $"WEIGHTS_{set}", -1), 4)));
            }

            if (sets.Count == 0)
            {
                return;
            }

            var found = new List<BoneWeight1>();
            for (var vertex = 0; vertex < count; vertex++)
            {
                found.Clear();
                var total = 0f;
                foreach (var (joints, weights) in sets)
                {
                    for (var i = vertex * 4; i < vertex * 4 + 4; i++)
                    {
                        if (weights[i] > 0)
                        {
                            found.Add(new BoneWeight1 { boneIndex = joints[i], weight = weights[i] });
                            total += weights[i];
                        }
                    }
                }

                if (found.Count == 0)
                {
                    found.Add(new BoneWeight1 { boneIndex = 0, weight = 1 });
                    total = 1;
                }

                // Unity wants the strongest first, and a sum of one.
                found.Sort((a, b) => b.weight.CompareTo(a.weight));
                foreach (var one in found)
                {
                    influences.Add(new BoneWeight1 { boneIndex = one.boneIndex, weight = one.weight / total });
                    used.Add(one.boneIndex);
                }

                perVertex.Add((byte)found.Count);
            }
        }

        private static void Bind(Gltf gltf, Dictionary<string, object> skin, Mesh mesh, SkinnedMeshRenderer renderer, Transform[] nodes, HashSet<int> used)
        {
            var bones = Gltf.Ints(skin, "joints").Select(joint => nodes[joint]).ToArray();
            var given = gltf.Floats(Gltf.Int(skin, "inverseBindMatrices", -1), 16);
            var poses = new Matrix4x4[bones.Length];
            for (var bone = 0; bone < bones.Length; bone++)
            {
                for (var column = 0; column < 4; column++)
                {
                    for (var row = 0; row < 4; row++)
                    {
                        // Mirrored on both sides: only the numbers that mix X with another axis change sign.
                        var value = given[bone * 16 + column * 4 + row];
                        poses[bone][row, column] = (row == 0) != (column == 0) ? -value : value;
                    }
                }
            }

            mesh.bindposes = poses;
            renderer.sharedMesh = mesh;
            renderer.bones = bones;

            // Unity keeps a hero on screen by a box that follows this bone: the lowest one above every bone in use, so
            // the box moves with the body in clips that travel. Half as large again, for arms and capes.
            var follow = CommonParent(used.Where(i => i < bones.Length).Select(i => bones[i]).ToList()) ?? bones[0];
            renderer.rootBone = follow;
            var box = new Bounds(follow.InverseTransformPoint(mesh.bounds.center), Vector3.zero);
            for (var corner = 0; corner < 8; corner++)
            {
                var signs = new Vector3((corner & 1) * 2 - 1, (corner & 2) - 1, (corner & 4) / 2 - 1);
                box.Encapsulate(follow.InverseTransformPoint(mesh.bounds.center + Vector3.Scale(mesh.bounds.extents, signs)));
            }

            box.Expand(box.size * 0.5f);
            renderer.localBounds = box;
        }

        private static Transform CommonParent(List<Transform> bones)
        {
            if (bones.Count == 0)
            {
                return null;
            }

            var candidate = bones[0];
            while (candidate != null && !bones.All(bone => bone.IsChildOf(candidate)))
            {
                candidate = candidate.parent;
            }

            return candidate;
        }

        private Material[] LoadMaterials(AssetImportContext context, Gltf gltf)
        {
            var folder = $"{Path.GetDirectoryName(context.assetPath)?.Replace('\\', '/')}/{HeroMaterials.Folder}";
            var chosen = GetExternalObjectMap();
            return HeroMaterials.NamesOf(gltf).Select(name =>
            {
                if (chosen.TryGetValue(new SourceAssetIdentifier(typeof(Material), name), out var other) && other is Material replaced)
                {
                    return replaced;
                }

                var material = AssetDatabase.LoadAssetAtPath<Material>($"{folder}/{name}.mat");
                if (material == null)
                {
                    context.LogImportWarning($"The material {folder}/{name}.mat is missing. Send the hero from {Branding.ProductName} again to get it back.");
                }

                return material;
            }).ToArray();
        }

        /// <param name="pose">The bones, when the prefab is to stand in this clip's first frame; else null.</param>
        private static AnimationClip BuildClip(Gltf gltf, Dictionary<string, object> entry, string[] paths, PackageClip listed, Transform[] pose)
        {
            var samplers = Gltf.Items(entry, "samplers");
            var bindings = new List<EditorCurveBinding>();
            var curves = new List<AnimationCurve>();
            var allTimes = new Dictionary<int, float[]>();
            var end = 0f;
            var closes = true;

            foreach (var channel in Gltf.Items(entry, "channels"))
            {
                var target = Gltf.Child(channel, "target");
                var node = Gltf.Int(target, "node", -1);
                var kind = Gltf.Text(target, "path");
                if (node < 0)
                {
                    continue;
                }

                var sampler = samplers[Gltf.Int(channel, "sampler", -1)];
                var step = Gltf.Text(sampler, "interpolation") switch
                {
                    null or "LINEAR" => false,
                    "STEP" => true,
                    var other => throw new InvalidDataException($"The clip \"{listed.GltfName}\" uses {other} keys, which this package does not read."),
                };
                var input = Gltf.Int(sampler, "input", -1);
                if (!allTimes.TryGetValue(input, out var times))
                {
                    allTimes[input] = times = gltf.Floats(input, 1);
                }

                if (times.Length == 0)
                {
                    continue;
                }

                end = Mathf.Max(end, times[times.Length - 1]);
                var output = Gltf.Int(sampler, "output", -1);
                var last = times.Length - 1;
                switch (kind)
                {
                    case "translation":
                    case "scale":
                    {
                        var raw = gltf.Floats(output, 3);
                        var values = Enumerable.Range(0, times.Length).Select(i => kind == "scale" ? Scale(raw, i * 3) : Position(raw, i * 3)).ToArray();
                        closes &= (values[0] - values[last]).sqrMagnitude <= SamePosition * SamePosition;
                        for (var axis = 0; axis < 3; axis++)
                        {
                            var a = axis;
                            Add(node, kind == "scale" ? "m_LocalScale." : "m_LocalPosition.", axis, times, i => values[i][a], step);
                        }

                        if (pose != null && kind == "scale")
                        {
                            pose[node].localScale = values[0];
                        }
                        else if (pose != null)
                        {
                            pose[node].localPosition = values[0];
                        }

                        break;
                    }

                    case "rotation":
                    {
                        var raw = gltf.Floats(output, 4);
                        var values = new Quaternion[times.Length];
                        for (var i = 0; i < values.Length; i++)
                        {
                            // A rotation and its negative are the same turn; Unity blends the four numbers, so
                            // neighbours must have the same sign.
                            var q = Rotation(raw, i * 4);
                            values[i] = i > 0 && Quaternion.Dot(values[i - 1], q) < 0 ? new Quaternion(-q.x, -q.y, -q.z, -q.w) : q;
                        }

                        closes &= Quaternion.Angle(values[0], values[last]) <= SameRotation;
                        for (var axis = 0; axis < 4; axis++)
                        {
                            var a = axis;
                            Add(node, "m_LocalRotation.", axis, times, i => values[i][a], step);
                        }

                        if (pose != null)
                        {
                            pose[node].localRotation = values[0];
                        }

                        break;
                    }
                }
            }

            // A pose of one frame still needs a length, and one curve that reaches it.
            var rate = (float)listed.Fps;
            end = Mathf.Max(end, 1 / rate);
            if (curves.Count > 0 && curves.All(curve => curve[curve.length - 1].time < end))
            {
                curves[0].AddKey(new Keyframe(end, curves[0][curves[0].length - 1].value, 0, 0));
            }

            var clip = new AnimationClip { frameRate = Mathf.Abs(rate - Mathf.Round(rate)) <= 0.05f ? Mathf.Round(rate) : rate };
            AnimationUtility.SetEditorCurves(clip, bindings.ToArray(), curves.ToArray());

            // The package says which clips the game repeats. One from before it did is measured: does it end as it began?
            var settings = AnimationUtility.GetAnimationClipSettings(clip);
            settings.loopTime = listed.Loops ?? (closes && listed.Frames > 1);
            AnimationUtility.SetAnimationClipSettings(clip, settings);
            return clip;

            void Add(int node, string property, int axis, float[] times, Func<int, float> value, bool step)
            {
                bindings.Add(EditorCurveBinding.FloatCurve(paths[node], typeof(Transform), property + "xyzw"[axis]));
                curves.Add(Curve(times, value, step));
            }
        }

        /// <summary>Straight lines between the keys, as in the file. A value that never changes needs one key only.</summary>
        private static AnimationCurve Curve(float[] times, Func<int, float> value, bool step)
        {
            var first = value(0);
            var constant = true;
            for (var i = 1; i < times.Length && constant; i++)
            {
                constant = Mathf.Abs(value(i) - first) <= 1e-6f;
            }

            if (constant)
            {
                return new AnimationCurve(new Keyframe(times[0], first, 0, 0));
            }

            var keys = new Keyframe[times.Length];
            var arriving = 0f;
            for (var i = 0; i < keys.Length; i++)
            {
                var here = value(i);
                var leaving = i + 1 >= keys.Length ? 0 : step ? float.PositiveInfinity : (value(i + 1) - here) / (times[i + 1] - times[i]);
                keys[i] = new Keyframe(times[i], here, arriving, leaving);
                arriving = leaving;
            }

            return new AnimationCurve(keys);
        }

        /// <summary>A controller with the start clip alone, so the prefab moves in Play mode as it is.</summary>
        private static AnimatorController BuildController(AssetImportContext context, string name, AnimationClip start)
        {
            var controller = new AnimatorController { name = $"{name} Animator" };
            controller.AddLayer("Base Layer");
            var machine = controller.layers[0].stateMachine;
            var state = machine.AddState(start.name);
            state.motion = start;
            machine.hideFlags = state.hideFlags = HideFlags.HideInHierarchy;
            context.AddObjectToAsset("controller", controller);
            context.AddObjectToAsset("controller layer", machine);
            context.AddObjectToAsset("controller state", state);
            return controller;
        }

        // Mirrored in X: see the summary.
        private static Vector3 Position(float[] v, int at) => new Vector3(-v[at], v[at + 1], v[at + 2]);

        private static Vector3 Scale(float[] v, int at) => new Vector3(v[at], v[at + 1], v[at + 2]);

        private static Quaternion Rotation(float[] v, int at) => new Quaternion(v[at], -v[at + 1], -v[at + 2], v[at + 3]).normalized;
    }
}
