using System.Buffers.Binary;
using System.Text.Json.Nodes;
using DeadlockTools.Core.Weapons;

namespace DeadlockTools.Source2.Export;

/// <summary>
/// Cuts one thing out of a hero's glTF: Mina's umbrella without Mina. Keeps the parts' triangles with only the corners
/// they use, the bones that move them and the bones those hang from, and of the animations, materials and pictures
/// what is left to use. Nothing is changed about what stays, so it fits the hero's own export in place and time.
/// </summary>
internal sealed class GltfCut
{
    private const int UnsignedByte = 5121;
    private const int UnsignedShort = 5123;
    private const int UnsignedInt = 5125;
    private const int Float = 5126;
    private const int ArrayBuffer = 34962;
    private const int ElementArrayBuffer = 34963;

    private readonly JsonObject gltf;
    private readonly byte[] bytes;
    private readonly MemoryStream kept = new();
    private readonly JsonArray accessors = [];
    private readonly JsonArray views = [];

    private GltfCut(JsonNode gltf, byte[] bytes)
    {
        this.gltf = gltf.AsObject();
        this.bytes = bytes;
    }

    /// <param name="meshes">The model's meshes: what the glTF calls each, and the name <paramref name="parts"/> use.</param>
    /// <returns>What the glTF calls the meshes now. A mesh that lost some of its materials is named after those it kept.</returns>
    public static Dictionary<string, string> Keep(JsonNode gltf, string folder, IReadOnlyList<WeaponPart> parts, IEnumerable<(string GltfName, string Name)> meshes)
    {
        var bin = Path.Combine(folder, Uri.UnescapeDataString((string?)gltf["buffers"]?[0]?["uri"] ?? throw new InvalidDataException("The model has no meshes to cut from.")));
        var cut = new GltfCut(gltf, File.ReadAllBytes(bin));
        var names = cut.Meshes(parts, meshes.ToDictionary(static m => m.GltfName, static m => m.Name, StringComparer.Ordinal));
        cut.Bones();
        cut.Materials(folder);
        cut.gltf["accessors"] = cut.accessors;
        cut.gltf["bufferViews"] = cut.views;
        cut.gltf["buffers"]![0]!["byteLength"] = (int)cut.kept.Length;
        File.WriteAllBytes(bin, cut.kept.ToArray());
        return names;
    }

    private Dictionary<string, string> Meshes(IReadOnlyList<WeaponPart> parts, Dictionary<string, string> meshNames)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var newMeshes = new JsonArray();
        var newIndex = new Dictionary<int, int>();
        var nodes = gltf["nodes"]!.AsArray();
        for (var i = 0; i < gltf["meshes"]!.AsArray().Count; i++)
        {
            var mesh = gltf["meshes"]![i]!.DeepClone().AsObject();
            var name = (string)mesh["name"]!;
            var source = meshNames.GetValueOrDefault(name, name);
            var all = mesh["primitives"]!.AsArray();
            var primitives = all.Where(p => parts.Any(part => part.Has(source, MaterialName(p!)))).Select(static p => p!.DeepClone().AsObject()).ToList();
            if (primitives.Count == 0)
            {
                continue;
            }

            var newName = primitives.Count == all.Count ? name : $"{name}.{Path.GetFileNameWithoutExtension(MaterialName(primitives[0]))}";
            names[name] = newName;
            mesh["name"] = newName;

            // Expressions of a face that shares the mesh. No weapon has any.
            mesh.Remove("weights");
            (mesh["extras"] as JsonObject)?.Remove("targetNames");
            foreach (var group in primitives.GroupBy(static p => (int)p["attributes"]!["POSITION"]!))
            {
                Compact([.. group]);
            }

            newIndex[i] = newMeshes.Count;
            mesh["primitives"] = new JsonArray([.. primitives]);
            newMeshes.Add(mesh);
        }

        if (newMeshes.Count == 0)
        {
            throw new InvalidDataException($"The glTF has none of the parts {string.Join(", ", parts)}.");
        }

        gltf["meshes"] = newMeshes;
        foreach (var node in nodes.OfType<JsonObject>().Where(static n => n.ContainsKey("mesh")))
        {
            if (newIndex.TryGetValue((int)node["mesh"]!, out var index))
            {
                node["mesh"] = index;
                if ((string?)node["name"] is { } name && names.TryGetValue(name, out var newName))
                {
                    node["name"] = newName;
                }
            }
            else
            {
                node.Remove("mesh");
                node.Remove("skin");
            }
        }

        return names;
    }

    private string MaterialName(JsonNode primitive) =>
        (int?)primitive["material"] is { } index ? (string?)gltf["materials"]![index]!["name"] ?? "" : "";

    /// <summary>Gives primitives that share their corners new ones: only those their triangles use.</summary>
    private void Compact(IReadOnlyList<JsonObject> primitives)
    {
        var corners = primitives.Select(p => Whole((int)p["indices"]!)).ToList();
        var used = corners.SelectMany(static c => c).Distinct().Order().ToArray();
        var place = new Dictionary<int, int>(used.Length);
        for (var i = 0; i < used.Length; i++)
        {
            place[used[i]] = i;
        }

        var moved = new Dictionary<int, int>();
        for (var i = 0; i < primitives.Count; i++)
        {
            primitives[i].Remove("targets");
            var attributes = primitives[i]["attributes"]!.AsObject();
            foreach (var (name, old) in attributes.ToList())
            {
                var index = (int)old!;
                if (!moved.TryGetValue(index, out var copy))
                {
                    moved[index] = copy = Copy(index, used, name == "POSITION");
                }

                attributes[name] = copy;
            }

            primitives[i]["indices"] = AddIndices([.. corners[i].Select(c => place[c])], used.Length);
        }
    }

    /// <summary>Drops every bone nothing left follows, and what the animations say about it.</summary>
    private void Bones()
    {
        var nodes = gltf["nodes"]!.AsArray().Select(static n => n!.AsObject()).ToList();
        var parent = new int[nodes.Count];
        Array.Fill(parent, -1);
        for (var i = 0; i < nodes.Count; i++)
        {
            foreach (var child in nodes[i]["children"]?.AsArray() ?? [])
            {
                parent[(int)child!] = i;
            }
        }

        var keep = new HashSet<int>();
        void KeepWithParents(int node)
        {
            for (; node >= 0 && keep.Add(node); node = parent[node])
            {
            }
        }

        var followed = FollowedBones(nodes);
        for (var i = 0; i < nodes.Count; i++)
        {
            if (nodes[i].ContainsKey("mesh"))
            {
                KeepWithParents(i);
            }
        }

        foreach (var (skin, slots) in followed)
        {
            foreach (var slot in slots)
            {
                KeepWithParents((int)gltf["skins"]![skin]!["joints"]![slot]!);
            }
        }

        Skins(followed, keep);

        var order = keep.Order().ToArray();
        var place = order.Select(static (old, at) => (old, at)).ToDictionary(static x => x.old, static x => x.at);
        var newNodes = new JsonArray();
        foreach (var i in order)
        {
            var node = nodes[i].DeepClone().AsObject();
            Refer(node, "children", place);
            newNodes.Add(node);
        }

        gltf["nodes"] = newNodes;
        foreach (var scene in gltf["scenes"]!.AsArray())
        {
            Refer(scene!.AsObject(), "nodes", place);
        }

        foreach (var skin in gltf["skins"]?.AsArray() ?? [])
        {
            Refer(skin!.AsObject(), "joints", place);
            if ((int?)skin["skeleton"] is { } root)
            {
                skin["skeleton"] = place[root];
            }
        }

        Animations(place);
    }

    /// <summary>For each skin still in use, which of its bones have a corner that follows them.</summary>
    private Dictionary<int, SortedSet<int>> FollowedBones(IReadOnlyList<JsonObject> nodes)
    {
        var result = new Dictionary<int, SortedSet<int>>();
        foreach (var node in nodes.Where(static n => n.ContainsKey("mesh") && n.ContainsKey("skin")))
        {
            var skin = (int)node["skin"]!;
            var slots = result.TryGetValue(skin, out var known) ? known : result[skin] = [];
            foreach (var attributes in gltf["meshes"]![(int)node["mesh"]!]!["primitives"]!.AsArray().Select(static p => p!["attributes"]!))
            {
                for (var set = 0; attributes[$"JOINTS_{set}"] is { } joints; set++)
                {
                    var bones = Numbers((int)joints);
                    var weights = Numbers((int)attributes[$"WEIGHTS_{set}"]!);
                    for (var i = 0; i < bones.Length; i++)
                    {
                        if (weights[i] > 0)
                        {
                            slots.Add((int)bones[i]);
                        }
                    }
                }
            }
        }

        return result;
    }

    /// <summary>Shortens each skin's list of bones, and points the corners at the new places.</summary>
    private void Skins(Dictionary<int, SortedSet<int>> followed, HashSet<int> keep)
    {
        if (gltf["skins"] is not JsonArray skins)
        {
            return;
        }

        var newSkins = new JsonArray();
        var newIndex = new Dictionary<int, int>();
        var done = new HashSet<int>();
        foreach (var index in followed.Keys.Order())
        {
            var skin = skins[index]!.DeepClone().AsObject();
            var joints = skin["joints"]!.AsArray().Select(static j => (int)j!).ToArray();
            var slots = Enumerable.Range(0, joints.Length).Where(slot => keep.Contains(joints[slot])).ToArray();
            var place = slots.Select(static (old, at) => (old, at)).ToDictionary(static x => x.old, static x => x.at);
            skin["joints"] = new JsonArray([.. slots.Select(s => (JsonNode)joints[s])]);
            if ((int?)skin["inverseBindMatrices"] is { } matrices)
            {
                skin["inverseBindMatrices"] = Copy(matrices, slots, bounds: false, vertices: false);
            }

            foreach (var mesh in gltf["nodes"]!.AsArray().Where(n => n!["mesh"] is not null && (int?)n["skin"] == index).Select(n => gltf["meshes"]![(int)n!["mesh"]!]!))
            {
                foreach (var attributes in mesh["primitives"]!.AsArray().Select(static p => p!["attributes"]!))
                {
                    for (var set = 0; attributes[$"JOINTS_{set}"] is { } accessor; set++)
                    {
                        if (done.Add((int)accessor))
                        {
                            Renumber((int)accessor, place);
                        }
                    }
                }
            }

            newIndex[index] = newSkins.Count;
            newSkins.Add(skin);
        }

        foreach (var node in gltf["nodes"]!.AsArray().OfType<JsonObject>().Where(static n => n.ContainsKey("skin")))
        {
            node["skin"] = newIndex[(int)node["skin"]!];
        }

        if (newSkins.Count > 0)
        {
            gltf["skins"] = newSkins;
        }
        else
        {
            gltf.Remove("skins");
        }
    }

    private void Animations(Dictionary<int, int> nodes)
    {
        var moved = new Dictionary<int, int>();
        int Moved(int accessor) => moved.TryGetValue(accessor, out var copy) ? copy : moved[accessor] = Copy(accessor, null, bounds: false, vertices: false);

        var result = new JsonArray();
        foreach (var animation in gltf["animations"]?.AsArray() ?? [])
        {
            var channels = new JsonArray();
            var samplers = new JsonArray();
            foreach (var channel in animation!["channels"]!.AsArray())
            {
                if ((int?)channel!["target"]!["node"] is not { } node || !nodes.TryGetValue(node, out var place) || (string?)channel["target"]!["path"] == "weights")
                {
                    continue;
                }

                var copy = channel.DeepClone();
                var sampler = animation["samplers"]![(int)channel["sampler"]!]!.DeepClone();
                sampler["input"] = Moved((int)sampler["input"]!);
                sampler["output"] = Moved((int)sampler["output"]!);
                copy["target"]!["node"] = place;
                copy["sampler"] = samplers.Count;
                samplers.Add(sampler);
                channels.Add(copy);
            }

            if (channels.Count > 0)
            {
                var copy = animation.DeepClone();
                copy["channels"] = channels;
                copy["samplers"] = samplers;
                result.Add(copy);
            }
        }

        if (result.Count > 0)
        {
            gltf["animations"] = result;
        }
        else
        {
            gltf.Remove("animations");
        }
    }

    /// <summary>Drops the materials nothing uses, their textures, and the pictures of those on disk.</summary>
    private void Materials(string folder)
    {
        var primitives = gltf["meshes"]!.AsArray().SelectMany(static m => m!["primitives"]!.AsArray()).Select(static p => p!.AsObject()).ToList();
        Shorten("materials", primitives.Where(static p => p.ContainsKey("material")).Select(static p => (p, "material")));

        var textures = new List<(JsonObject, string)>();
        void Find(JsonNode? node)
        {
            foreach (var (name, value) in (node as JsonObject)?.ToList() ?? [])
            {
                if (name.EndsWith("Texture", StringComparison.Ordinal) && value is JsonObject info && info.ContainsKey("index"))
                {
                    textures.Add((info, "index"));
                }

                Find(value);
            }
        }

        foreach (var material in gltf["materials"]?.AsArray() ?? [])
        {
            Find(material);
        }

        var before = Files();
        Shorten("textures", textures);
        Shorten("images", (gltf["textures"]?.AsArray() ?? []).Select(static t => t!.AsObject()).Where(static t => t.ContainsKey("source")).Select(static t => (t, "source")));
        foreach (var file in before.Except(Files()))
        {
            File.Delete(Path.Combine(folder, file));
        }

        HashSet<string> Files() => [.. (gltf["images"]?.AsArray() ?? []).Select(static i => (string?)i!["uri"]).OfType<string>()
            .Where(static u => !u.StartsWith("data:", StringComparison.Ordinal)).Select(Uri.UnescapeDataString)];
    }

    /// <summary>Keeps of a list what is pointed at, and points there again.</summary>
    private void Shorten(string list, IEnumerable<(JsonObject Owner, string Name)> pointers)
    {
        if (gltf[list] is not JsonArray old)
        {
            return;
        }

        var place = new Dictionary<int, int>();
        var result = new JsonArray();
        foreach (var (owner, name) in pointers.ToList())
        {
            var index = (int)owner[name]!;
            if (!place.TryGetValue(index, out var at))
            {
                place[index] = at = result.Count;
                result.Add(old[index]!.DeepClone());
            }

            owner[name] = at;
        }

        if (result.Count > 0)
        {
            gltf[list] = result;
        }
        else
        {
            gltf.Remove(list);
        }
    }

    private static void Refer(JsonObject owner, string name, Dictionary<int, int> place)
    {
        if (owner[name] is JsonArray old)
        {
            var kept = old.Select(static i => (int)i!).Where(place.ContainsKey).Select(i => (JsonNode)place[i]).ToArray();
            if (kept.Length > 0)
            {
                owner[name] = new JsonArray(kept);
            }
            else
            {
                owner.Remove(name);
            }
        }
    }

    // ---- Numbers

    private static int WidthOf(int type) => type switch
    {
        5120 or UnsignedByte => 1,
        5122 or UnsignedShort => 2,
        UnsignedInt or Float => 4,
        _ => throw new InvalidDataException($"The glTF has numbers of the unknown type {type}."),
    };

    private static int CountOf(string type) => type switch
    {
        "SCALAR" => 1,
        "VEC2" => 2,
        "VEC3" => 3,
        "VEC4" => 4,
        "MAT4" => 16,
        _ => throw new InvalidDataException($"The glTF has numbers in the unknown shape {type}."),
    };

    /// <summary>Where the numbers of one of the hero's accessors are.</summary>
    private (int Start, int Stride, int Size, JsonNode Accessor) Find(int index)
    {
        var accessor = gltf["accessors"]![index]!;
        if (accessor["sparse"] is not null || (int?)accessor["bufferView"] is not { } viewIndex)
        {
            throw new InvalidDataException("The glTF exporter wrote numbers in a way this app does not cut.");
        }

        var view = gltf["bufferViews"]![viewIndex]!;
        var size = WidthOf((int)accessor["componentType"]!) * CountOf((string)accessor["type"]!);
        return (((int?)view["byteOffset"] ?? 0) + ((int?)accessor["byteOffset"] ?? 0), (int?)view["byteStride"] ?? size, size, accessor);
    }

    /// <summary>Copies an accessor, or only some of its elements, and returns the number of the copy.</summary>
    private int Copy(int index, int[]? elements, bool bounds, bool vertices = true)
    {
        var (start, stride, size, accessor) = Find(index);
        var count = elements?.Length ?? (int)accessor["count"]!;
        // Corners must start at multiples of four bytes.
        var step = vertices ? (size + 3) / 4 * 4 : size;
        var copy = new byte[count * step];
        for (var i = 0; i < count; i++)
        {
            bytes.AsSpan(start + (elements?[i] ?? i) * stride, size).CopyTo(copy.AsSpan(i * step));
        }

        var view = AddView(copy, vertices ? ArrayBuffer : null);
        if (step != size)
        {
            view["byteStride"] = step;
        }

        var described = accessor.DeepClone().AsObject();
        described["bufferView"] = views.Count - 1;
        described["count"] = count;
        described.Remove("byteOffset");
        if (elements is not null)
        {
            described.Remove("min");
            described.Remove("max");
        }

        if (bounds)
        {
            var (min, max) = (new float[3], new float[3]);
            Array.Fill(min, float.MaxValue);
            Array.Fill(max, float.MinValue);
            for (var i = 0; i < count; i++)
            {
                for (var axis = 0; axis < 3; axis++)
                {
                    var value = BinaryPrimitives.ReadSingleLittleEndian(copy.AsSpan(i * step + axis * 4));
                    min[axis] = Math.Min(min[axis], value);
                    max[axis] = Math.Max(max[axis], value);
                }
            }

            described["min"] = new JsonArray([.. min.Select(static v => (JsonNode)v)]);
            described["max"] = new JsonArray([.. max.Select(static v => (JsonNode)v)]);
        }

        accessors.Add(described);
        return accessors.Count - 1;
    }

    private JsonObject AddView(byte[] data, int? target)
    {
        while (kept.Length % 4 != 0)
        {
            kept.WriteByte(0);
        }

        var view = new JsonObject { ["buffer"] = 0, ["byteOffset"] = (int)kept.Length, ["byteLength"] = data.Length };
        if (target is not null)
        {
            view["target"] = target;
        }

        kept.Write(data);
        views.Add(view);
        return view;
    }

    private int AddIndices(int[] corners, int vertices)
    {
        // The highest number means "start over" in some programs, so it is not used for a corner.
        var small = vertices < ushort.MaxValue;
        var data = new byte[corners.Length * (small ? 2 : 4)];
        for (var i = 0; i < corners.Length; i++)
        {
            if (small)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i * 2), (ushort)corners[i]);
            }
            else
            {
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(i * 4), (uint)corners[i]);
            }
        }

        AddView(data, ElementArrayBuffer);
        accessors.Add(new JsonObject { ["bufferView"] = views.Count - 1, ["componentType"] = small ? UnsignedShort : UnsignedInt, ["count"] = corners.Length, ["type"] = "SCALAR" });
        return accessors.Count - 1;
    }

    /// <summary>The corners of a primitive's triangles, from the hero's numbers.</summary>
    private int[] Whole(int index)
    {
        var (start, stride, size, accessor) = Find(index);
        var result = new int[(int)accessor["count"]!];
        for (var i = 0; i < result.Length; i++)
        {
            var from = bytes.AsSpan(start + i * stride, size);
            result[i] = size switch { 1 => from[0], 2 => BinaryPrimitives.ReadUInt16LittleEndian(from), _ => (int)BinaryPrimitives.ReadUInt32LittleEndian(from) };
        }

        return result;
    }

    /// <summary>All numbers of one of the copies, as they are stored.</summary>
    private float[] Numbers(int copy)
    {
        var (view, width, count, step) = Layout(copy);
        var data = kept.GetBuffer();
        var type = (int)accessors[copy]!["componentType"]!;
        var result = new float[(int)accessors[copy]!["count"]! * count];
        for (var i = 0; i < result.Length; i++)
        {
            var from = data.AsSpan(view + i / count * step + i % count * width, width);
            result[i] = type switch { UnsignedByte => from[0], UnsignedShort => BinaryPrimitives.ReadUInt16LittleEndian(from), Float => BinaryPrimitives.ReadSingleLittleEndian(from), _ => throw new InvalidDataException($"Bones or weights are of type {type}.") };
        }

        return result;
    }

    /// <summary>Bones that are gone were only named by corners that do not follow them: those point at the first bone.</summary>
    private void Renumber(int copy, Dictionary<int, int> place)
    {
        var (view, width, count, step) = Layout(copy);
        var data = kept.GetBuffer();
        for (var i = 0; i < (int)accessors[copy]!["count"]! * count; i++)
        {
            var at = data.AsSpan(view + i / count * step + i % count * width, width);
            var now = place.GetValueOrDefault(width == 1 ? at[0] : BinaryPrimitives.ReadUInt16LittleEndian(at));
            if (width == 1)
            {
                at[0] = (byte)now;
            }
            else
            {
                BinaryPrimitives.WriteUInt16LittleEndian(at, (ushort)now);
            }
        }
    }

    private (int Start, int Width, int Count, int Step) Layout(int copy)
    {
        var accessor = accessors[copy]!;
        var view = views[(int)accessor["bufferView"]!]!;
        var width = WidthOf((int)accessor["componentType"]!);
        var count = CountOf((string)accessor["type"]!);
        return ((int)view["byteOffset"]!, width, count, (int?)view["byteStride"] ?? width * count);
    }
}
