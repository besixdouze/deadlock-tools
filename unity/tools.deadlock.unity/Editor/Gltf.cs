// SPDX-License-Identifier: MIT
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DeadlockTools.Unity
{
    /// <summary>
    /// The parts of glTF 2.0 the app's packages use: triangles, one buffer, skins, PBR materials and linear or stepped
    /// animation. Anything else is refused by name, never skipped in silence. Values are the file's own; HeroImporter
    /// turns the axes around.
    /// </summary>
    internal sealed class Gltf
    {
        private readonly Dictionary<string, object> root;
        private readonly ArraySegment<byte> buffer;

        public Gltf(string json, ArraySegment<byte> buffer)
        {
            root = Json.Parse(json) as Dictionary<string, object> ?? throw new InvalidDataException("The glTF file must hold a JSON object.");
            this.buffer = buffer;
            var needed = Texts(root, "extensionsRequired");
            if (needed.Count > 0)
            {
                throw new InvalidDataException($"The glTF file needs {string.Join(", ", needed)}, which this package does not read.");
            }

            Accessors = Items(root, "accessors");
            Views = Items(root, "bufferViews");
            Nodes = Items(root, "nodes");
            Meshes = Items(root, "meshes");
            Skins = Items(root, "skins");
            Materials = Items(root, "materials");
            Animations = Items(root, "animations");
            Textures = Items(root, "textures");
            Images = Items(root, "images");
        }

        private List<Dictionary<string, object>> Accessors { get; }
        private List<Dictionary<string, object>> Views { get; }
        public List<Dictionary<string, object>> Nodes { get; }
        public List<Dictionary<string, object>> Meshes { get; }
        public List<Dictionary<string, object>> Skins { get; }
        public List<Dictionary<string, object>> Materials { get; }
        public List<Dictionary<string, object>> Animations { get; }
        private List<Dictionary<string, object>> Textures { get; }
        private List<Dictionary<string, object>> Images { get; }

        /// <summary>The nodes at the top of the scene.</summary>
        public List<int> SceneNodes()
        {
            var scenes = Items(root, "scenes");
            var scene = Int(root, "scene", 0);
            return scene < scenes.Count ? Ints(scenes[scene], "nodes") : new List<int>();
        }

        /// <summary>The name of the glTF's one buffer file, beside the .gltf.</summary>
        public static string BufferUri(string json)
        {
            var buffers = Items(Json.Parse(json) as Dictionary<string, object> ?? new Dictionary<string, object>(), "buffers");
            if (buffers.Count != 1 || Text(buffers[0], "uri") == null)
            {
                throw new InvalidDataException($"The glTF file has {buffers.Count} buffers; one file beside it was expected.");
            }

            return Uri.UnescapeDataString(Text(buffers[0], "uri"));
        }

        /// <summary>The image file a material's texture entry points at, or null when it has none.</summary>
        public string ImageFile(Dictionary<string, object> textureInfo)
        {
            if (textureInfo == null)
            {
                return null;
            }

            var texture = Int(textureInfo, "index", -1);
            var image = texture >= 0 && texture < Textures.Count ? Int(Textures[texture], "source", -1) : -1;
            var uri = image >= 0 && image < Images.Count ? Text(Images[image], "uri") : null;
            return uri == null ? null : Uri.UnescapeDataString(uri);
        }

        public int Count(int accessor) => Int(Accessors[accessor], "count", 0);

        /// <summary>An accessor's numbers, one after another. Whole-number types marked normalized become 0 to 1.</summary>
        public float[] Floats(int accessor, int components)
        {
            var at = Locate(accessor, components, out var count, out var stride, out var type);
            var result = new float[count * components];
            if (type == 5126 && stride == components * 4)
            {
                Buffer.BlockCopy(buffer.Array, at, result, 0, result.Length * 4);
                return result;
            }

            var normalized = Accessors[accessor].TryGetValue("normalized", out var flag) && flag is true;
            var size = SizeOf(type);
            for (var i = 0; i < count; i++)
            {
                for (var c = 0; c < components; c++)
                {
                    var from = at + i * stride + c * size;
                    result[i * components + c] = type switch
                    {
                        5126 => BitConverter.ToSingle(buffer.Array, from),
                        5121 when normalized => buffer.Array[from] / 255f,
                        5123 when normalized => BitConverter.ToUInt16(buffer.Array, from) / 65535f,
                        _ => throw new InvalidDataException($"Accessor {accessor} has number type {type}, which this package does not read here."),
                    };
                }
            }

            return result;
        }

        /// <summary>An accessor's whole numbers: triangle corners and joints.</summary>
        public int[] Wholes(int accessor, int components)
        {
            var at = Locate(accessor, components, out var count, out var stride, out var type);
            var size = SizeOf(type);
            var result = new int[count * components];
            for (var i = 0; i < count; i++)
            {
                for (var c = 0; c < components; c++)
                {
                    var from = at + i * stride + c * size;
                    result[i * components + c] = type switch
                    {
                        5121 => buffer.Array[from],
                        5123 => BitConverter.ToUInt16(buffer.Array, from),
                        5125 => checked((int)BitConverter.ToUInt32(buffer.Array, from)),
                        _ => throw new InvalidDataException($"Accessor {accessor} has number type {type}; whole numbers were expected."),
                    };
                }
            }

            return result;
        }

        private int Locate(int accessor, int components, out int count, out int stride, out int type)
        {
            if (accessor < 0 || accessor >= Accessors.Count)
            {
                throw new InvalidDataException($"The glTF file has no accessor {accessor}.");
            }

            var entry = Accessors[accessor];
            if (entry.ContainsKey("sparse"))
            {
                throw new InvalidDataException("The glTF file has sparse accessors, which this package does not read.");
            }

            var shape = Text(entry, "type");
            if (components != shape switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, "MAT4" => 16, _ => 0 })
            {
                throw new InvalidDataException($"Accessor {accessor} is {shape}; {components} numbers were expected.");
            }

            var view = Int(entry, "bufferView", -1);
            if (view < 0 || view >= Views.Count)
            {
                throw new InvalidDataException($"Accessor {accessor} has no data.");
            }

            type = Int(entry, "componentType", 0);
            count = Int(entry, "count", 0);
            var width = components * SizeOf(type);
            stride = Int(Views[view], "byteStride", 0);
            stride = stride == 0 ? width : stride;
            var at = (long)Int(Views[view], "byteOffset", 0) + Int(entry, "byteOffset", 0);
            if (count < 0 || at < 0 || count > 0 && at + (long)(count - 1) * stride + width > buffer.Count)
            {
                throw new InvalidDataException($"Accessor {accessor} reaches outside the buffer.");
            }

            return checked((int)(buffer.Offset + at));
        }

        private static int SizeOf(int type) => type switch
        {
            5120 or 5121 => 1,
            5122 or 5123 => 2,
            5125 or 5126 => 4,
            _ => throw new InvalidDataException($"Unknown glTF number type {type}."),
        };

        // Reading one field, with the value glTF gives it when it is left out.

        public static List<Dictionary<string, object>> Items(Dictionary<string, object> from, string key) =>
            from.TryGetValue(key, out var value) && value is List<object> list ? list.OfType<Dictionary<string, object>>().ToList() : new List<Dictionary<string, object>>();

        public static Dictionary<string, object> Child(Dictionary<string, object> from, string key) =>
            from != null && from.TryGetValue(key, out var value) ? value as Dictionary<string, object> : null;

        public static string Text(Dictionary<string, object> from, string key) => from.TryGetValue(key, out var value) ? value as string : null;

        public static List<string> Texts(Dictionary<string, object> from, string key) =>
            from.TryGetValue(key, out var value) && value is List<object> list ? list.OfType<string>().ToList() : new List<string>();

        public static List<int> Ints(Dictionary<string, object> from, string key) =>
            from.TryGetValue(key, out var value) && value is List<object> list ? list.OfType<long>().Select(n => checked((int)n)).ToList() : new List<int>();

        public static int Int(Dictionary<string, object> from, string key, int missing) =>
            from != null && from.TryGetValue(key, out var value) && value is long number ? checked((int)number) : missing;

        public static float Float(Dictionary<string, object> from, string key, float missing) =>
            from != null && from.TryGetValue(key, out var value) ? Number(value, missing) : missing;

        public static float[] Floats(Dictionary<string, object> from, string key, params float[] missing) =>
            from != null && from.TryGetValue(key, out var value) && value is List<object> list && list.Count == missing.Length
                ? list.Select((n, i) => Number(n, missing[i])).ToArray()
                : missing;

        private static float Number(object value, float missing) => value is long whole ? whole : value is double real ? (float)real : missing;
    }
}
