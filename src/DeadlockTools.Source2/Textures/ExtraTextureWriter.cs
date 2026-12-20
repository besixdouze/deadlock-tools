using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Heroes;
using DeadlockTools.Source2.Vpk;
using ValveResourceFormat.IO;
using ValveResourceFormat.ResourceTypes;

namespace DeadlockTools.Source2.Textures;

/// <summary>
/// Texture extraction for material inputs glTF has no slot for. They are decoded to PNG and listed in the
/// manifest so a later toon material in Blender can use them.
/// </summary>
internal static class ExtraTextureWriter
{
    public const string FolderName = "extra_textures";

    /// <summary>Texture parameter to file suffix and meaning, for the report.</summary>
    public static readonly IReadOnlyDictionary<string, (string Suffix, string Meaning)> Params = new Dictionary<string, (string, string)>
    {
        ["g_tTintMaskRimLightMask"] = ("tint_rim_mask", "R: tint mask, G: rim light mask"),
        ["g_tNprTransmissiveColor"] = ("shadow_tint", "NPR transmissive colour, tints the bounce light in shadow (sRGB)"),
        ["g_tNprOutlineMask"] = ("outline_mask", "NPR outline mask"),
    };

    /// <summary>Placeholder textures the game uses when a material sets none.</summary>
    public static bool IsDefaultTexture(string path) => path.StartsWith("materials/default/", StringComparison.OrdinalIgnoreCase);

    /// <returns>Parameter to PNG path relative to the package folder.</returns>
    public static Dictionary<string, string> Write(GameSession session, MaterialSummary material, string packageFolder, List<string> warnings, CancellationToken ct)
    {
        var written = new Dictionary<string, string>(StringComparer.Ordinal);
        var materialName = Path.GetFileNameWithoutExtension(material.Path);

        foreach (var (param, (suffix, _)) in Params)
        {
            ct.ThrowIfCancellationRequested();

            if (!material.Textures.TryGetValue(param, out var texturePath) || IsDefaultTexture(texturePath))
            {
                continue;
            }

            var relative = $"{FolderName}/{materialName}_{suffix}.png";
            try
            {
                using var resource = session.LoadCompiled(texturePath);
                if (resource.DataBlock is not Texture texture)
                {
                    warnings.Add($"{texturePath} ({param} of {material.Path}) did not load as a texture.");
                    continue;
                }

                using var bitmap = texture.GenerateBitmap();
                var png = TextureExtract.ToPngImage(bitmap);
                var target = Path.Combine(packageFolder, FolderName, Path.GetFileName(relative));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllBytes(target, png);
                written[param] = relative;
            }
            catch (AssetFailureException e)
            {
                warnings.Add($"{param} of {material.Path}: {FailureKinds.Describe(e.Kind)}. {e.Message}");
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                warnings.Add($"{param} of {material.Path} could not be converted to PNG ({FailureKinds.Describe(FailureKind.ExportConversion)}): {e.Message}");
            }
        }

        return written;
    }
}
