using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace DeadlockTools.Source2.Export;

/// <summary>The numbers in the .bin beside the glTF. New ones go to its end, so nothing that is there moves.</summary>
internal sealed class GltfBuffers(JsonNode gltf, string folder)
{
    private const int UnsignedByte = 5121;
    private const int UnsignedShort = 5123;
    private const int UnsignedInt = 5125;
    private const int Float = 5126;

    private readonly MemoryStream added = new();
    private byte[]? bytes;

    public bool HasNew => added.Length > 0;

    private string Path => System.IO.Path.Combine(folder, Uri.UnescapeDataString((string?)gltf["buffers"]![0]!["uri"] ?? throw new InvalidDataException("the mesh is not in a file.")));

    private byte[] Bytes => bytes ??= File.ReadAllBytes(Path);

    /// <summary>An accessor's numbers one after the other; whole numbers become 0 to 1.</summary>
    public float[] Read(int index, int size)
    {
        var accessor = gltf["accessors"]![index]!;
        var view = gltf["bufferViews"]![(int?)accessor["bufferView"] ?? throw new InvalidDataException("the painted colours have no numbers.")]!;
        if (((int?)view["buffer"] ?? 0) != 0 || (string?)accessor["type"] != $"VEC{size}")
        {
            throw new InvalidDataException("the glTF exporter wrote the painted colours in a way this app does not read.");
        }

        var type = (int)accessor["componentType"]!;
        var width = type switch { UnsignedByte => 1, UnsignedShort => 2, Float => 4, _ => throw new InvalidDataException($"the painted colours are of type {type}.") };
        var stride = (int?)view["byteStride"] ?? width * size;
        var start = ((int?)view["byteOffset"] ?? 0) + ((int?)accessor["byteOffset"] ?? 0);
        var result = new float[(int)accessor["count"]! * size];
        for (var i = 0; i < result.Length; i++)
        {
            var from = Bytes.AsSpan(start + i / size * stride + i % size * width, width);
            result[i] = width switch
            {
                1 => from[0] / 255f,
                2 => BinaryPrimitives.ReadUInt16LittleEndian(from) / 65535f,
                _ => BinaryPrimitives.ReadSingleLittleEndian(from),
            };
        }

        return result;
    }

    /// <summary>The corners of a part's triangles.</summary>
    public int[] ReadWhole(int index)
    {
        var accessor = gltf["accessors"]![index]!;
        var view = gltf["bufferViews"]![(int?)accessor["bufferView"] ?? throw new InvalidDataException("a part has no triangles.")]!;
        var width = (int)accessor["componentType"]! switch { UnsignedByte => 1, UnsignedShort => 2, UnsignedInt => 4, var type => throw new InvalidDataException($"a part's triangles are of type {type}.") };
        var start = ((int?)view["byteOffset"] ?? 0) + ((int?)accessor["byteOffset"] ?? 0);
        var result = new int[(int)accessor["count"]!];
        for (var i = 0; i < result.Length; i++)
        {
            var from = Bytes.AsSpan(start + i * width, width);
            result[i] = width switch { 1 => from[0], 2 => BinaryPrimitives.ReadUInt16LittleEndian(from), _ => (int)BinaryPrimitives.ReadUInt32LittleEndian(from) };
        }

        return result;
    }

    /// <summary>Four numbers for every vertex, 16 bits each: 8 are too few for dark colours stored as light.</summary>
    public int Add(float[] values)
    {
        while ((Bytes.Length + added.Length) % 4 != 0)
        {
            added.WriteByte(0);
        }

        var numbers = Array.ConvertAll(values, static v => (ushort)MathF.Round(Math.Clamp(v, 0f, 1f) * 65535f));
        var views = gltf["bufferViews"]!.AsArray();
        views.Add(new JsonObject { ["buffer"] = 0, ["byteOffset"] = Bytes.Length + (int)added.Length, ["byteLength"] = numbers.Length * 2, ["target"] = 34962 });
        added.Write(MemoryMarshal.AsBytes(numbers.AsSpan()));

        var accessors = gltf["accessors"]!.AsArray();
        accessors.Add(new JsonObject { ["bufferView"] = views.Count - 1, ["componentType"] = UnsignedShort, ["normalized"] = true, ["count"] = numbers.Length / 4, ["type"] = "VEC4" });
        return accessors.Count - 1;
    }

    public void Save()
    {
        if (!HasNew)
        {
            return;
        }

        using (var stream = new FileStream(Path, FileMode.Append))
        {
            added.WriteTo(stream);
        }

        gltf["buffers"]![0]!["byteLength"] = Bytes.Length + (int)added.Length;
    }
}
