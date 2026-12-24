using System.Buffers.Binary;
using System.Text.Json.Nodes;

namespace DeadlockTools.Source2.Export;

/// <summary>
/// Gives the tangents the sign glTF asks for. The game's bitangent runs down the image and its shader turns the green
/// channel of the normal map around to suit (DecodeHemiOctahedronNormal, GetBitangent). The PNGs keep green pointing
/// up, as glTF wants, but the tangents still carry the game's sign, so programs that use them (Unreal, Unity) would
/// show every bump lit from the wrong side. Blender works tangents out itself and is not affected.
/// </summary>
internal static class GltfTangents
{
    private const int Float = 5126;

    /// <summary>Turns the sign (w) of every tangent around in the .bin beside the glTF. Returns how many there were.</summary>
    public static int UseGltfSign(JsonNode gltf, string folder)
    {
        var accessors = (gltf["meshes"]?.AsArray() ?? [])
            .SelectMany(static mesh => mesh?["primitives"]?.AsArray() ?? [])
            .Select(static part => (int?)part?["attributes"]?["TANGENT"])
            .OfType<int>()
            .Distinct()
            .Select(index => gltf["accessors"]![index]!)
            .ToList();

        var count = 0;
        foreach (var group in accessors.GroupBy(accessor => (int?)View(gltf, accessor)["buffer"] ?? 0))
        {
            var path = Path.Combine(folder, Uri.UnescapeDataString((string)gltf["buffers"]![group.Key]!["uri"]!));
            var bytes = File.ReadAllBytes(path);
            var done = new HashSet<int>(); // two accessors may share their numbers
            foreach (var accessor in group)
            {
                if ((int)accessor["componentType"]! != Float || (string)accessor["type"]! != "VEC4")
                {
                    throw new InvalidDataException("The glTF exporter wrote tangents that are not four floats.");
                }

                var view = View(gltf, accessor);
                var stride = (int?)view["byteStride"] ?? 16;
                var start = ((int?)view["byteOffset"] ?? 0) + ((int?)accessor["byteOffset"] ?? 0);
                for (var i = 0; i < (int)accessor["count"]!; i++)
                {
                    var at = start + i * stride + 12;
                    if (done.Add(at))
                    {
                        var w = bytes.AsSpan(at, 4);
                        BinaryPrimitives.WriteSingleLittleEndian(w, -BinaryPrimitives.ReadSingleLittleEndian(w));
                        count++;
                    }
                }
            }

            File.WriteAllBytes(path, bytes);
        }

        return count;
    }

    private static JsonNode View(JsonNode gltf, JsonNode accessor) => gltf["bufferViews"]![(int)accessor["bufferView"]!]!;
}
