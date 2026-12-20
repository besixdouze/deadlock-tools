using DeadlockTools.Core.Weapons;
using DeadlockTools.Source2.Models;
using ValveResourceFormat.Blocks;
using ValveResourceFormat.ResourceTypes;

namespace DeadlockTools.Source2.Weapons;

/// <summary>Weapon relationships: sums each mesh's skin weight per model bone, after the bone remap table.</summary>
internal static class SkinWeightReader
{
    public static List<MeshWeights> Read(LoadedModel model)
    {
        var result = new List<MeshWeights>(model.Meshes.Count);

        foreach (var mesh in model.Meshes)
        {
            var sums = new Dictionary<int, double>();
            var remap = model.Model.GetRemapTable(mesh.Index);
            var boneWeightCount = mesh.Mesh.BoneWeightCount;

            foreach (var buffer in mesh.Mesh.VBIB.VertexBuffers)
            {
                if (buffer.ElementCount == 0 || boneWeightCount == 0)
                {
                    continue;
                }

                var indexField = buffer.InputLayoutFields.FirstOrDefault(static f => f.SemanticName == "BLENDINDICES");
                if (indexField.SemanticName is null)
                {
                    continue;
                }

                var indices = VBIB.GetBlendIndicesArray(buffer, indexField, remap);
                var slots = indices.Length / (int)buffer.ElementCount;

                var weightField = buffer.InputLayoutFields.FirstOrDefault(static f => f.SemanticName is "BLENDWEIGHT" or "BLENDWEIGHTS");
                float[]? weights = null;
                if (weightField.SemanticName is not null)
                {
                    weights = [.. VBIB.GetBlendWeightsArray(buffer, weightField).SelectMany(static v => new[] { v.X, v.Y, v.Z, v.W })];
                }

                for (var i = 0; i < indices.Length; i++)
                {
                    // Without a weights attribute VRF spreads weight evenly over the first BoneWeightCount slots.
                    var weight = weights is not null
                        ? (i < weights.Length ? weights[i] : 0f)
                        : (i % slots < boneWeightCount ? 1f / boneWeightCount : 0f);

                    if (weight > 0)
                    {
                        sums[indices[i]] = sums.GetValueOrDefault(indices[i]) + weight;
                    }
                }
            }

            result.Add(new MeshWeights(mesh.Index, mesh.Name, sums, mesh.Materials, mesh.BodyGroupChoices));
        }

        return result;
    }
}
