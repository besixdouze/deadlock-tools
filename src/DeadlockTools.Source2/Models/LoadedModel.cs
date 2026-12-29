using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Source2.Vpk;
using ValveResourceFormat;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.Serialization.KeyValues;
using VMesh = ValveResourceFormat.ResourceTypes.Mesh;

namespace DeadlockTools.Source2.Models;

/// <summary>A mesh of the model at the LOD the glTF exporter writes.</summary>
/// <param name="Name">The mesh's own name, which the exporter's MeshFilter compares against.</param>
/// <param name="GltfName">The node and mesh name the glTF exporter gives it.</param>
internal sealed record ModelMeshEntry(int Index, string Name, string GltfName, VMesh Mesh, bool VisibleByDefault, IReadOnlyList<string> Materials, IReadOnlyList<string> BodyGroupChoices);

/// <summary>
/// Model extraction: a loaded vmdl and the meshes the exporter will write, in the order it writes them.
/// Owns the resources it loads.
/// </summary>
internal sealed class LoadedModel : IDisposable
{
    private readonly List<Resource> ownedResources = [];

    private LoadedModel(string path, Resource resource, Model model)
    {
        Path = path;
        Resource = resource;
        Model = model;
        ownedResources.Add(resource);
    }

    public string Path { get; }
    public Resource Resource { get; }
    public Model Model { get; }
    public List<ModelMeshEntry> Meshes { get; } = [];
    public List<string> Warnings { get; } = [];

    public static LoadedModel Load(GameSession session, string modelPath)
    {
        var resource = session.LoadCompiled(modelPath);
        if (resource.DataBlock is not Model model)
        {
            resource.Dispose();
            throw new AssetFailureException(FailureKind.UnsupportedFormat, modelPath, $"{modelPath} did not load as a model.");
        }

        var loaded = new LoadedModel(modelPath, resource, model);
        try
        {
            loaded.ReadMeshes(session);
            return loaded;
        }
        catch
        {
            loaded.Dispose();
            throw;
        }
    }

    private void ReadMeshes(GameSession session)
    {
        var groups = Model.MeshGroups;
        var lod = Model.LodInfo.LowestLevel;
        var modelName = System.IO.Path.GetFileNameWithoutExtension(Path);

        // A model that declares no mesh groups shows every mesh.
        var hasGroups = groups.Names.Count > 1;

        foreach (var m in Model.GetEmbeddedMeshesForLod(lod))
        {
            Meshes.Add(Entry(m.MeshIndex, m.Name, $"{modelName}.{m.Name}", m.Mesh));
        }

        foreach (var m in Model.GetReferenceMeshNamesForLod(lod))
        {
            Resource meshResource;
            try
            {
                meshResource = session.LoadCompiled(m.MeshName);
            }
            catch (AssetFailureException e)
            {
                Warnings.Add($"Mesh {m.MeshName} could not be loaded ({FailureKinds.Describe(e.Kind)}); it is left out.");
                continue;
            }

            ownedResources.Add(meshResource);
            var name = System.IO.Path.GetFileNameWithoutExtension(m.MeshName);
            Meshes.Add(Entry(m.MeshIndex, name, name, (VMesh)meshResource.DataBlock!));
        }

        // The game puts Rat King's armour on piece by piece, so all of it is off by default. A model that would show
        // nothing shows everything instead; the viewport does the same.
        if (Meshes.All(static m => !m.VisibleByDefault))
        {
            for (var i = 0; i < Meshes.Count; i++)
            {
                Meshes[i] = Meshes[i] with { VisibleByDefault = true };
            }
        }

        ModelMeshEntry Entry(int index, string name, string gltfName, VMesh mesh)
        {
            var mask = groups.GetMeshMask(index);
            var visible = !hasGroups || (mask & groups.DefaultMask) != 0;
            var choices = hasGroups
                ? groups.Names.Where((_, i) => i < 64 && (mask & 1UL << i) != 0).ToList()
                : [];

            return new ModelMeshEntry(index, name, gltfName, mesh, visible, MaterialsOf(mesh), choices);
        }
    }

    private static List<string> MaterialsOf(VMesh mesh) =>
        [.. mesh.Data.GetArray("m_sceneObjects")
            .SelectMany(static so => so.GetArray("m_drawCalls"))
            .Select(static dc => dc.GetStringProperty("m_material"))
            .Where(static m => !string.IsNullOrEmpty(m))
            .Distinct(StringComparer.OrdinalIgnoreCase)];

    public void Dispose()
    {
        foreach (var resource in ownedResources)
        {
            resource.Dispose();
        }

        ownedResources.Clear();
    }
}
