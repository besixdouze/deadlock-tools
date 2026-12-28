using System.Globalization;
using System.Text;
using DeadlockTools.Core;
using DeadlockTools.Core.Compatibility;
using DeadlockTools.Core.Export;
using DeadlockTools.Core.Heroes;
using DeadlockTools.Source2.Textures;

namespace DeadlockTools.Source2.Export;

/// <summary>report.md: what is in the package and what to watch for, in plain language.</summary>
internal static class ReportWriter
{
    public static string Write(PackageManifest manifest, HeroDetail detail, ExportRequest request, TimeSpan elapsed)
    {
        var text = new StringBuilder();
        var inv = CultureInfo.InvariantCulture;

        text.AppendLine(inv, $"# {manifest.Hero.Name}, game build {manifest.GameBuild}");
        text.AppendLine();
        text.AppendLine(inv, $"Exported by {Branding.ProductName} {manifest.AppVersion} ({Branding.Disclaimer}) with {manifest.Parser}.");
        if (manifest.TestedBuild is { } tested)
        {
            text.AppendLine(inv, $"{Compatibility.Describe(manifest.GameBuild, tested)}");
        }

        text.AppendLine(inv, $"Export took {elapsed.TotalSeconds:0.0} s.");
        text.AppendLine();

        text.AppendLine("## Contents");
        text.AppendLine();
        text.AppendLine(detail.BoneCount == 0
            ? $"- Model: `{manifest.Hero.Model}`. The game gives it no skeleton, so it is a plain mesh."
            : string.Create(inv, $"- Model: `{manifest.Hero.Model}`, {detail.BoneCount} bones, roots {string.Join(" and ", detail.RootBones.Where(static b => !DeadlockTools.Core.Skeletons.SkeletonNames.IsClothBone(b)))}{(detail.RootBones.Any(DeadlockTools.Core.Skeletons.SkeletonNames.IsClothBone) ? $" plus {detail.RootBones.Count(DeadlockTools.Core.Skeletons.SkeletonNames.IsClothBone)} cloth bones, which follow their anchor bones rigidly (no cloth simulation in glTF)" : "")}."));
        text.AppendLine(inv, $"- Meshes: {string.Join(", ", manifest.Meshes.Select(static m => m.GltfName))}.");
        text.AppendLine(detail.Clips.Count == 0 && manifest.Kind == AssetKind.Prop
            ? "- Clips: none. The game does not animate this model."
            : string.Create(inv, $"- Clips: {manifest.Clips.Count} of {detail.Clips.Count}. Start clip: {manifest.StartClip ?? "none"}."));
        if (manifest.Kind == AssetKind.Hero)
        {
            WriteHeroFacts(text, manifest);
        }

        var hidden = detail.Meshes.Where(static m => !m.VisibleByDefault).Select(static m => m.Name).ToList();
        if (hidden.Count > 0)
        {
            text.AppendLine(request.IncludeHiddenMeshes
                ? $"- Included meshes the game hides by default: {string.Join(", ", hidden)}."
                : $"- Left out meshes the game hides by default: {string.Join(", ", hidden)}.");
        }

        text.AppendLine();
        text.AppendLine("## What glTF cannot carry");
        text.AppendLine();
        text.AppendLine("- Colour, normal, roughness, ambient occlusion and glow are in the glTF materials.");
        text.AppendLine(inv, $"- These have no glTF slot and are saved as PNG in `{ExtraTextureWriter.FolderName}/`, listed per material in manifest.json:");
        foreach (var (param, (_, meaning)) in ExtraTextureWriter.Params)
        {
            text.AppendLine(inv, $"  - `{param}`: {meaning}.");
        }

        text.AppendLine("- Every material keeps all of its shader parameters in `extras.vmat`; Blender shows them as custom properties.");
        if (detail.BoneCount > 0)
        {
            WriteRigLimits(text, detail);
        }

        text.AppendLine();
        text.AppendLine("## Warnings");
        text.AppendLine();
        if (manifest.Warnings.Count == 0)
        {
            text.AppendLine("None.");
        }

        foreach (var warning in manifest.Warnings)
        {
            text.AppendLine(inv, $"- {warning}");
        }

        return text.ToString();
    }

    private static void WriteHeroFacts(StringBuilder text, PackageManifest manifest)
    {
        var inv = CultureInfo.InvariantCulture;
        text.AppendLine(manifest.StartPose == StartPose.Rest
            ? $"- After import: the rest (A) pose, weapon and held items {(manifest.RestPoseWeapon == RestPoseWeapon.Hidden ? "hidden until a clip plays" : "shown where the game leaves them")}."
            : "- After import: the start clip.");
        text.AppendLine(inv, $"- Weapon: {(manifest.Weapon.Parts.Count > 0 ? Parts(manifest.Weapon.Parts) : "not found")} ({manifest.Weapon.Confidence.ToString().ToLowerInvariant()} confidence). {manifest.Weapon.Explanation}");
        if (manifest.HeldItems.Count > 0)
        {
            text.AppendLine(inv, $"- Other held items: {Parts(manifest.HeldItems)}.");
        }

        if (manifest.Weapon.RelatedModels.Count > 0)
        {
            text.AppendLine(inv, $"- Separate weapon models beside the hero, not attached: {string.Join(", ", manifest.Weapon.RelatedModels)}.");
        }
    }

    private static string Parts(List<ManifestWeaponPart> parts) => string.Join(", ", parts.Select(static p => p.Material is null ? p.Mesh : $"{p.Mesh} (material {p.Material})"));

    private static void WriteRigLimits(StringBuilder text, HeroDetail detail)
    {
        text.AppendLine("- Cloth bones are pinned stiffly to their anchors: there is no cloth simulation in the animation.");
        text.AppendLine("- Face-shape (morph) animation is not written for animation graph clips.");
        text.AppendLine("- Additive clips are composed over the bind pose, so they show as full poses.");
        text.AppendLine(CultureInfo.InvariantCulture, $"- Root motion is baked into the parentless bones ({string.Join(", ", detail.RootBones.Select(static b => $"`{b}`"))}).");
    }
}
