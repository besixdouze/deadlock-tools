using DeadlockTools.Core.Weapons;
using DeadlockTools.Source2.Models;
using ValveResourceFormat.Blocks;
using ValveResourceFormat.IO;
using ValveResourceFormat.Serialization.KeyValues;

namespace DeadlockTools.Source2.Weapons;

/// <summary>
/// Weapon relationships: sums the skin weight of each draw call (one material section, one glTF primitive) per model
/// bone, after the bone remap table, and reads the model's attachments.
/// </summary>
internal static class SkinWeightReader
{
    /// <param name="only">The meshes to read. Null: all.</param>
    public static List<MeshWeights> Read(LoadedModel model, Func<ModelMeshEntry, bool>? only = null)
    {
        var result = new List<MeshWeights>(model.Meshes.Count);

        foreach (var mesh in model.Meshes.Where(only ?? (static _ => true)))
        {
            var remap = model.Model.GetRemapTable(mesh.Index);
            var vbib = mesh.Mesh.VBIB;
            var boneWeightCount = mesh.Mesh.BoneWeightCount;
            var skins = new Dictionary<int, (ushort[] Indices, float[]? Weights, int Slots)>();

            for (var b = 0; b < vbib.VertexBuffers.Count; b++)
            {
                var buffer = vbib.VertexBuffers[b];
                var indexField = buffer.InputLayoutFields.FirstOrDefault(static f => f.SemanticName == "BLENDINDICES");
                if (buffer.ElementCount == 0 || boneWeightCount == 0 || indexField.SemanticName is null)
                {
                    continue;
                }

                var indices = VBIB.GetBlendIndicesArray(buffer, indexField, remap);
                var weightField = buffer.InputLayoutFields.FirstOrDefault(static f => f.SemanticName is "BLENDWEIGHT" or "BLENDWEIGHTS");
                float[]? weights = weightField.SemanticName is null
                    ? null
                    : [.. VBIB.GetBlendWeightsArray(buffer, weightField).SelectMany(static v => new[] { v.X, v.Y, v.Z, v.W })];
                skins[b] = (indices, weights, indices.Length / (int)buffer.ElementCount);
            }

            var sections = new List<SectionWeights>();
            foreach (var drawCall in mesh.Mesh.Data.GetArray("m_sceneObjects").SelectMany(static so => so.GetArray("m_drawCalls")))
            {
                var material = Path.GetFileNameWithoutExtension(drawCall.GetStringProperty("m_material") ?? "");
                var indexBuffer = vbib.IndexBuffers[drawCall.GetSubCollection("m_indexBuffer").GetInt32Property("m_hBuffer")];
                var vertices = GltfModelExporter.ReadIndices(indexBuffer,
                    drawCall.GetInt32Property("m_nStartIndex"), drawCall.GetInt32Property("m_nIndexCount"), drawCall.GetInt32Property("m_nBaseVertex"))
                    .Distinct().ToArray();

                var sums = new Dictionary<int, double>();
                foreach (var vertexBuffer in drawCall.GetArray("m_vertexBuffers"))
                {
                    if (!skins.TryGetValue(vertexBuffer.GetInt32Property("m_hBuffer"), out var skin))
                    {
                        continue;
                    }

                    foreach (var vertex in vertices)
                    {
                        for (var slot = 0; slot < skin.Slots; slot++)
                        {
                            var i = vertex * skin.Slots + slot;
                            if (i >= skin.Indices.Length)
                            {
                                break;
                            }

                            // Without a weights attribute VRF spreads weight evenly over the first BoneWeightCount slots.
                            var weight = skin.Weights is not null
                                ? (i < skin.Weights.Length ? skin.Weights[i] : 0f)
                                : (slot < boneWeightCount ? 1f / boneWeightCount : 0f);

                            if (weight > 0)
                            {
                                sums[skin.Indices[i]] = sums.GetValueOrDefault(skin.Indices[i]) + weight;
                            }
                        }
                    }
                }

                sections.Add(new SectionWeights(material, vertices.Length, sums));
            }

            result.Add(new MeshWeights(mesh.Index, mesh.Name, sections, mesh.BodyGroupChoices));
        }

        return result;
    }

    public static List<AttachmentRef> Attachments(LoadedModel model) =>
        [.. model.Model.Attachments.Values.Select(static a =>
            new AttachmentRef(a.Name, [.. Enumerable.Range(0, a.Length).Select(i => a[i].Name ?? "")]))];
}
