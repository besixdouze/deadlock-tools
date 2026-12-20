using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Heroes;
using DeadlockTools.Source2.Vpk;
using ValveResourceFormat.ResourceTypes;

namespace DeadlockTools.Source2.Materials;

/// <summary>Material reading: shader name and texture inputs of each vmat.</summary>
internal static class MaterialReader
{
    public static MaterialSummary Read(GameSession session, string materialPath, List<string> warnings)
    {
        try
        {
            using var resource = session.LoadCompiled(materialPath);
            if (resource.DataBlock is not Material material)
            {
                warnings.Add($"{materialPath} did not load as a material.");
                return new MaterialSummary(materialPath, "", new Dictionary<string, string>(), Loaded: false);
            }

            return new MaterialSummary(materialPath, material.ShaderName, new Dictionary<string, string>(material.TextureParams), Loaded: true);
        }
        catch (AssetFailureException e)
        {
            warnings.Add($"Material {materialPath}: {FailureKinds.Describe(e.Kind)}. {e.Message}");
            return new MaterialSummary(materialPath, "", new Dictionary<string, string>(), Loaded: false);
        }
    }
}
