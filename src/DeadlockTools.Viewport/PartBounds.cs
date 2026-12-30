using System.Numerics;
using DeadlockTools.Core.Weapons;
using ValveKeyValue;
using ValveResourceFormat.Blocks;
using ValveResourceFormat.IO;
using ValveResourceFormat.Renderer;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.Serialization.KeyValues;

namespace DeadlockTools.Viewport;

/// <summary>
/// Where some parts of a model are, at rest and in any pose of a clip. The renderer only knows the box of the whole
/// model, which is a hero's when the part is a gun. Kept as one box for every bone, around the corners that follow it most.
/// </summary>
internal sealed class PartBounds
{
    private readonly Dictionary<int, (Vector3 Min, Vector3 Max)> boxes = [];

    /// <summary>Every bone that moves the parts, by its place in the skeleton.</summary>
    public HashSet<int> Bones { get; } = [];

    /// <param name="loadMesh">Loads a mesh the model keeps in a file of its own.</param>
    public static PartBounds Read(Model model, IReadOnlyList<WeaponPart> parts, Func<string, Mesh?> loadMesh)
    {
        var bounds = new PartBounds();
        var lod = model.LodInfo.LowestLevel;
        var meshes = model.GetEmbeddedMeshesForLod(lod).Select(static m => (m.MeshIndex, m.Name, Mesh: (Mesh?)m.Mesh))
            .Concat(model.GetReferenceMeshNamesForLod(lod).Select(m => (m.MeshIndex, Name: Path.GetFileNameWithoutExtension(m.MeshName), Mesh: loadMesh(m.MeshName))));
        foreach (var (index, name, mesh) in meshes.Where(m => m.Mesh is not null && parts.Any(p => p.Mesh.Equals(m.Name, StringComparison.OrdinalIgnoreCase))))
        {
            foreach (var call in mesh!.Data.GetArray("m_sceneObjects").SelectMany(static o => o.GetArray("m_drawCalls")))
            {
                if (parts.Any(p => p.Has(name, call.GetStringProperty("m_material"))))
                {
                    bounds.Add(mesh, call, model.GetRemapTable(index));
                }
            }
        }

        return bounds;
    }

    private void Add(Mesh mesh, KVObject call, int[]? remap)
    {
        var buffers = mesh.VBIB;
        var corners = GltfModelExporter.ReadIndices(buffers.IndexBuffers[call.GetSubCollection("m_indexBuffer").GetInt32Property("m_hBuffer")],
            call.GetInt32Property("m_nStartIndex"), call.GetInt32Property("m_nIndexCount"), call.GetInt32Property("m_nBaseVertex")).Distinct().ToArray();

        Vector3[]? places = null;
        ushort[]? bones = null;
        Vector4[]? weights = null;
        foreach (var buffer in call.GetArray("m_vertexBuffers").Select(b => buffers.VertexBuffers[b.GetInt32Property("m_hBuffer")]))
        {
            foreach (var field in buffer.InputLayoutFields)
            {
                switch (field.SemanticName)
                {
                    case "POSITION" when field.SemanticIndex == 0:
                        places = VBIB.GetVector3AttributeArray(buffer, field);
                        break;
                    case "BLENDINDICES":
                        bones = VBIB.GetBlendIndicesArray(buffer, field, remap);
                        break;
                    case "BLENDWEIGHT" or "BLENDWEIGHTS":
                        weights = VBIB.GetBlendWeightsArray(buffer, field);
                        break;
                }
            }
        }

        if (places is null)
        {
            return;
        }

        var slots = bones is null ? 0 : bones.Length / places.Length;
        foreach (var corner in corners)
        {
            var bone = -1;
            if (slots > 0)
            {
                var most = 0;
                for (var slot = 0; slot < Math.Min(slots, 4) && weights is not null; slot++)
                {
                    most = weights[corner][slot] > weights[corner][most] ? slot : most;
                    if (weights[corner][slot] > 0)
                    {
                        Bones.Add(bones![corner * slots + slot]);
                    }
                }

                bone = bones![corner * slots + most];
                Bones.Add(bone);
            }

            var place = places[corner];
            boxes[bone] = boxes.TryGetValue(bone, out var box) ? (Vector3.Min(box.Min, place), Vector3.Max(box.Max, place)) : (place, place);
        }
    }

    /// <summary>The box around the parts as the model stands now, or null when they have no corners.</summary>
    public (Vector3 Min, Vector3 Max)? Now(AnimationController pose)
    {
        (Vector3 Min, Vector3 Max)? all = null;
        foreach (var (bone, box) in boxes)
        {
            var move = bone >= 0 && bone < pose.Pose.Length ? pose.InverseBindPose[bone] * pose.Pose[bone] : Matrix4x4.Identity;
            for (var corner = 0; corner < 8; corner++)
            {
                var at = Vector3.Transform(new Vector3((corner & 1) == 0 ? box.Min.X : box.Max.X, (corner & 2) == 0 ? box.Min.Y : box.Max.Y, (corner & 4) == 0 ? box.Min.Z : box.Max.Z), move);
                all = all is { } so ? (Vector3.Min(so.Min, at), Vector3.Max(so.Max, at)) : (at, at);
            }
        }

        return all;
    }
}
