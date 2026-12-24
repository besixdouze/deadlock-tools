using System.Collections.Concurrent;
using System.Numerics;
using DeadlockTools.Core.Diagnostics;
using ValveResourceFormat.IO;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.Utils;

namespace DeadlockTools.Source2.Maps;

internal enum AlphaUse
{
    /// <summary>Nothing reads the picture's alpha.</summary>
    None,

    /// <summary>How see-through the surface is.</summary>
    Opacity,

    /// <summary>Where the tint applies. glTF ignores the alpha of an opaque material; the Blender add-on reads it.</summary>
    TintMask,
}

internal enum SurfaceAlpha { Opaque, Mask, Blend }

/// <summary>How a vertex's painted colour (COLOR0) joins the tint of the thing it belongs to.</summary>
internal enum VertexPaint
{
    None,

    /// <summary>The paint's alpha says how much of it applies.</summary>
    WeighedByAlpha,

    Multiplied,
}

/// <summary>One channel of one texture.</summary>
internal readonly record struct TextureChannel(string Texture, int Channel);

/// <summary>What has to be done to a colour texture so that it looks the same without the game's shader.</summary>
/// <param name="ContrastSaturationBrightness">The shader's colour correction. All ones changes nothing.</param>
/// <param name="Tint">The material's own tint, sRGB as the material stores it.</param>
/// <param name="MaskContrast">Contrast and brightness applied to the tint mask.</param>
/// <param name="AlphaRange">Input low, input high, output low, output high of the opacity.</param>
internal sealed record ColorRecipe(
    string Texture,
    Vector3 ContrastSaturationBrightness,
    Vector3 Tint,
    int TintMode,
    bool TintIsMasked,
    TextureChannel? Mask,
    Vector2 MaskContrast,
    AlphaUse Alpha,
    TextureChannel? Opacity,
    Vector4 AlphaRange)
{
    /// <summary>A surface of one colour and no texture, for the shaders that need none.</summary>
    public static ColorRecipe Plain(Vector3 color) => new("", Vector3.One, color, 0, false, null, Vector2.UnitX, AlphaUse.None, null, new Vector4(0f, 1f, 0f, 1f));
}

/// <summary>Roughness and metalness, each a channel with contrast and brightness, or a plain number.</summary>
internal sealed record SurfaceRecipe(TextureChannel? Roughness, Vector2 RoughnessContrast, TextureChannel? Metalness, Vector2 MetalnessContrast, float PlainRoughness = 1f, float PlainMetalness = 0f);

/// <param name="Mask">Where it glows.</param>
/// <param name="AlbedoFactor">1 when the glow takes the surface's colour, 0 when it is the tint alone.</param>
internal sealed record GlowRecipe(TextureChannel Mask, Vector3 Tint, float Strength, float AlbedoFactor);

/// <summary>One of the three pictures of a window: the front with its frame, what hangs behind it, and the room.</summary>
/// <param name="Mask">Where it covers what is behind it. The last picture has none.</param>
/// <param name="OwnUv">It lies on the window's second UV set, which the picture of the front cannot follow.</param>
/// <param name="Glow">The shader's emissive level; 0 is dark.</param>
internal sealed record WindowPane(string Color, Vector3 ContrastSaturationBrightness, TextureChannel? Mask, bool OwnUv, float Glow, Vector3 GlowTint);

/// <summary>
/// The game draws rooms behind its windows in depth. A plain material cannot, so the three pictures are laid over each
/// other as seen straight from the front, with the light of the room.
/// </summary>
internal sealed record WindowRecipe(WindowPane Front, WindowPane Middle, WindowPane Back);

/// <summary>Where a layer's UVs come from.</summary>
/// <param name="Transform">Scale, rotation in degrees, and offset, in the shader's own order.</param>
/// <param name="PlanarTiling">Above 0 the layer is projected from the side it faces, this many units per repeat.</param>
/// <param name="StretchAxisU">1 to 3: the UV follows the object's scale along X, Y or Z.</param>
internal sealed record UvRecipe(Vector4 Transform, float PlanarTiling, int StretchAxisU, float StretchOriginU, int StretchAxisV, float StretchOriginV);

/// <summary>One surface of a map material: a blend material has two or three, every other has one.</summary>
internal sealed record MapSurface(
    ColorRecipe Color,
    string? Normal,
    SurfaceRecipe Surface,
    GlowRecipe? Glow,
    UvRecipe Uv,
    float TintStrength,
    bool VertexTintIsMasked)
{
    /// <summary>Set for windows; it then says both the colour and the glow.</summary>
    public WindowRecipe? Window { get; init; }
}

/// <summary>Where a layer starts to show along the painted blend value.</summary>
internal sealed record LayerReveal(string? Mask, bool Invert, float Offset, float Softness);

/// <summary>A game material as the map writer needs it.</summary>
internal sealed record MapMaterial(string Path, string Shader, IReadOnlyList<MapSurface> Layers)
{
    /// <summary>Reveal of layer 2 and layer 3.</summary>
    public IReadOnlyList<LayerReveal> Reveals { get; init; } = [];

    public SurfaceAlpha Alpha { get; init; }

    /// <summary>What a see-through surface's own opacity is multiplied by. Smoke is a quarter of what its texture says.</summary>
    public float Opacity { get; init; } = 1f;
    public float AlphaCutoff { get; init; } = 0.5f;
    public bool DoubleSided { get; init; }
    public bool Unlit { get; init; }
    public bool IsDecal { get; init; }

    /// <summary>The far skyline and the clouds over the map, which hide it from above.</summary>
    public bool IsBackdrop { get; init; }

    public VertexPaint Paint { get; init; }

    /// <summary>Roughness, metalness, glow and the amount of tint are painted per vertex instead of coming from textures.</summary>
    public bool SurfaceIsPainted { get; init; }
}

/// <summary>
/// Reads map materials into recipes. The environment shaders of the game mix, tint and project their textures in ways
/// glTF has no words for; the formulas followed here are the ones ValveResourceFormat's renderer documents for them.
/// </summary>
internal sealed class MapMaterialReader(MapArchive archive)
{
    private readonly ConcurrentDictionary<string, Lazy<MapMaterial?>> materials = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> problems = new(StringComparer.OrdinalIgnoreCase);
    private readonly ShaderDataProvider shaders = new(archive.Loader);

    public IEnumerable<string> Problems => problems.OrderBy(static p => p.Key, StringComparer.OrdinalIgnoreCase).Select(static p => p.Value);

    /// <summary>Null for the materials that only the map editor shows (triggers, clips), and for ones that cannot be read.</summary>
    public MapMaterial? Get(string path) => materials.GetOrAdd(path, p => new Lazy<MapMaterial?>(() => Read(p))).Value;

    private MapMaterial? Read(string path)
    {
        try
        {
            using var resource = archive.Load(path);
            if (resource.DataBlock is not Material material)
            {
                problems[path] = $"{path} did not load as a material; what it covers is left out.";
                return null;
            }

            return IsNotScenery(path, material) ? null : Describe(path, material);
        }
        catch (AssetFailureException e)
        {
            problems[path] = $"Material {path}: {FailureKinds.Describe(e.Kind)}. {e.Message} What it covers is left out.";
            return null;
        }
    }

    /// <summary>
    /// What only the map editor shows, and what is light rather than surface: additive glow and smoke cards and the
    /// veils in front of the bases. glTF cannot add light, so those would come out as solid sheets.
    /// </summary>
    private static bool IsNotScenery(string path, Material material) =>
        material.IntAttributes.ContainsKey("tools.toolsmaterial")
        || path.Contains("/editor/", StringComparison.OrdinalIgnoreCase)
        || material.IntParams.GetValueOrDefault("F_ADDITIVE_BLEND") == 1
        || material.ShaderName == "cosmic_veil.vfx";

    private static bool IsBackdrop(string path) =>
        path.Contains("/backdrop/", StringComparison.OrdinalIgnoreCase)
        || path.Contains("/clouds/", StringComparison.OrdinalIgnoreCase)
        || Path.GetFileName(path).Contains("cloud", StringComparison.OrdinalIgnoreCase);

    private MapMaterial Describe(string path, Material material)
    {
        var values = new Values(material);
        var attributes = shaders.GetIntAttributes(material);
        var isDecal = attributes.GetValueOrDefault("overlay") == 1 || values.Flag("F_DEPTHBIAS") || values.Flag("F_DEPTH_BIAS");
        var alpha = attributes.GetValueOrDefault("translucent") == 1 ? SurfaceAlpha.Blend
            : shaders.GetBlendState(material).AlphaToCoverageEnable ? SurfaceAlpha.Mask
            : SurfaceAlpha.Opaque;

        var common = new MapMaterial(path, material.ShaderName, [])
        {
            Alpha = alpha,
            AlphaCutoff = values.Number("g_flAlphaTestReference", values.Number("g_flAlphaTestReference1", 0.5f)),
            Opacity = alpha == SurfaceAlpha.Blend ? Math.Clamp(values.Number("g_flOpacityScale1", values.Number("g_flOpacityScale", 1f)), 0f, 1f) : 1f,
            DoubleSided = values.Flag("F_RENDER_BACKFACES"),
            Unlit = values.Flag("F_UNLIT"),
            IsDecal = isDecal,
            IsBackdrop = IsBackdrop(path),
        };

        return Path.GetFileNameWithoutExtension(material.ShaderName) switch
        {
            "environment_blend" => common with
            {
                Layers = [.. Enumerable.Range(1, values.Flag("F_LAYER_COUNT") ? 3 : 2).Select(i => EnvironmentLayer(values, i))],
                Reveals = [.. Enumerable.Range(2, values.Flag("F_LAYER_COUNT") ? 2 : 1).Select(i => Reveal(values, i))],
                Paint = VertexPaint.WeighedByAlpha,
            },
            "environment_layer" or "environment_texture_set" => common with { Layers = [EnvironmentLayer(values, 1)], Paint = VertexPaint.WeighedByAlpha },
            "environment_simple" => common with { Layers = [SimpleSurface(values)], Paint = VertexPaint.WeighedByAlpha, SurfaceIsPainted = true },
            "environment_parallax_layered" => common with { Layers = [Window(values)], Paint = VertexPaint.WeighedByAlpha },
            "black" or "black_unlit" => common with { Layers = [Blank(Vector3.Zero)] },
            "citadel_overlay" => common with { Layers = [Overlay(values)], Alpha = SurfaceAlpha.Blend, IsDecal = true },
            _ => common with
            {
                Layers = [Generic(values, material, alpha)],
                Alpha = values.Flag("F_GLASS") ? SurfaceAlpha.Blend : alpha,
                Paint = values.Flag("F_VERTEX_COLOR") || values.Flag("F_PAINT_VERTEX_COLORS") ? VertexPaint.Multiplied : VertexPaint.None,
            },
        };
    }

    private static MapSurface EnvironmentLayer(Values v, int layer)
    {
        var color = v.Texture($"g_tColor{layer}");
        var normal = v.Texture($"g_tNormalRoughness{layer}");
        var packed = v.Texture($"g_tPacked{layer}");
        var glow = v.Number($"g_fLayerSelfIllumScale{layer}", 1f);

        return new MapSurface(
            new ColorRecipe(
                color,
                v.Vector3($"g_vAlbedoContrastSaturationBrightness{layer}", Vector3.One),
                v.Vector3($"g_vColorTint{layer}", Vector3.One),
                v.Integer($"g_nTextureColorTintMode{layer}", 0),
                v.Bool($"g_bMaskColorTint{layer}", true),
                new TextureChannel(color, 3),
                v.Vector2($"g_vLayerTintMaskContrastBrightness{layer}", Vector2.UnitX),
                AlphaUse.TintMask,
                null,
                FullRange),
            normal,
            new SurfaceRecipe(
                new TextureChannel(normal, 3),
                v.Vector2($"g_vLayerRoughnessContrastBrightness{layer}", Vector2.UnitX),
                new TextureChannel(packed, 1),
                v.Vector2($"g_vLayerMetalnessContrastBrightness{layer}", Vector2.UnitX)),
            glow > 0f && packed.Length > 0 ? new GlowRecipe(new TextureChannel(packed, 0), v.Vector3($"g_vLayerSelfIllumTint{layer}", Vector3.One), glow, 1f) : null,
            Uv(v, v.Vector4($"g_vScaleRotationTranslation{layer}", Vector4.UnitX), v.Flag($"F_LAYER{layer}_BIPLANAR") ? v.Number($"g_flBiPlanarTiling{layer}", 196f) : 0f),
            v.Bool($"g_bModelTint{layer}", true) ? v.Number($"g_fVertexColorStrength{layer}", 1f) : 0f,
            v.Bool($"g_bMaskVertexColorTint{layer}", true));
    }

    private static LayerReveal Reveal(Values v, int layer) => new(
        v.Texture($"g_tRevealMask{layer}") is { Length: > 0 } mask ? mask : null,
        v.Bool($"g_bRevealInvert{layer}", false),
        v.Number($"g_flRevealOffset{layer}", 0f),
        v.Number($"g_flRevealSoftness{layer}", 0.125f));

    /// <summary>One colour texture with its tint mask in alpha; everything else is painted on the vertices.</summary>
    private static MapSurface SimpleSurface(Values v)
    {
        var color = v.Texture("g_tColor");
        return new MapSurface(
            new ColorRecipe(color, Vector3.One, Vector3.One, 0, false, new TextureChannel(color, 3), Vector2.UnitX, AlphaUse.TintMask, null, FullRange),
            null,
            new SurfaceRecipe(null, Vector2.UnitX, null, Vector2.UnitX),
            null,
            Uv(v, Vector4.UnitX, 0f),
            1f,
            true);
    }

    private static MapSurface Blank(Vector3 color) => new(
        ColorRecipe.Plain(color), null, new SurfaceRecipe(null, Vector2.UnitX, null, Vector2.UnitX), null, new UvRecipe(Vector4.UnitX, 0f, 0, 0f, 0, 0f), 0f, false);

    private static MapSurface Window(Values v)
    {
        var front = v.Texture("g_tColor");
        var normal = v.Texture("g_tNormalRoughness");
        var mask = new TextureChannel(v.Texture("g_tMask"), 0);
        WindowPane Pane(int number, TextureChannel? cover) => new(
            v.Texture($"g_tColor{number}"),
            v.Vector3($"g_vAlbedoContrastSaturationBrightness{number}", Vector3.One),
            cover,
            v.Bool($"g_bLayer{number}UseSecondaryUV", false),
            v.Number($"g_flEmissiveLevel{number}", 0f),
            v.Vector3($"g_vEmissiveTint{number}", Vector3.One));

        return new MapSurface(
            ColorRecipe.Plain(Vector3.One),
            normal,
            new SurfaceRecipe(new TextureChannel(normal, 3), Vector2.UnitX, null, Vector2.UnitX),
            null,
            Uv(v, Vector4.UnitX, 0f),
            v.Number("g_fVertexColorStrength1", 1f),
            true)
        {
            Window = new WindowRecipe(
                new WindowPane(front, v.Vector3("g_vAlbedoContrastSaturationBrightness1", Vector3.One), mask, false, 0f, Vector3.One),
                Pane(2, new TextureChannel(v.Texture("g_tMask2"), 0)),
                Pane(3, null)),
        };
    }

    private static MapSurface Overlay(Values v)
    {
        var color = v.Texture("g_tColor");
        var normal = v.Texture("g_tNormalRoughness");
        var mask = v.Texture("g_tSelfIllumTintMask");
        var glow = v.Number("g_flSelfIllumScale", 0f);
        var low = v.Vector2("g_vColorTranslucencyInputRange", Vector2.UnitY);
        var high = v.Vector2("g_vColorTranslucencyOutputRange", Vector2.UnitY);

        return new MapSurface(
            new ColorRecipe(
                color,
                Vector3.One,
                ColorSpace.SrgbLinearToGamma(v.Vector3("g_vColorTint", Vector3.One)), // this shader reads its tint as linear
                0,
                true,
                new TextureChannel(mask, 1),
                Vector2.UnitX,
                AlphaUse.Opacity,
                new TextureChannel(color, 3),
                new Vector4(low, high.X, high.Y)),
            normal,
            new SurfaceRecipe(new TextureChannel(normal, 3), Vector2.UnitX, null, Vector2.UnitX),
            glow > 0f && mask.Length > 0 ? new GlowRecipe(new TextureChannel(mask, 0), v.Vector3("g_vSelfIllumTint", Vector3.One), glow, 1f) : null,
            Uv(v, Vector4.UnitX, 0f),
            1f,
            true);
    }

    /// <summary>pbr and every shader without a reading of its own: the shader's own files say what each channel means.</summary>
    private MapSurface Generic(Values v, Material material, SurfaceAlpha alpha)
    {
        var channels = new Dictionary<string, TextureChannel>(StringComparer.Ordinal);
        foreach (var (parameter, texture) in material.TextureParams.OrderBy(static p => p.Key, StringComparer.Ordinal))
        {
            foreach (var (channel, name) in shaders.GetInputsForTexture(parameter, material))
            {
                // Layered shaders number their inputs; the first layer is the surface itself.
                var input = name.EndsWith('1') ? name[..^1] : name;
                channels.TryAdd(input, new TextureChannel(texture, channel.ValidChannels.FirstOrDefault()));
            }
        }

        TextureChannel? Channel(string name) => channels.TryGetValue(name, out var c) ? c : null;
        var color = Channel("TextureColor")?.Texture ?? v.Texture("g_tColor");
        var mask = Channel("TextureTintMask");
        var isGlass = v.Flag("F_GLASS");
        var glow = v.Flag("F_SELF_ILLUM") ? v.Number("g_flSelfIllumScale1", 0f) : 0f;

        return new MapSurface(
            new ColorRecipe(
                color,
                v.Vector3("g_vAlbedoContrastSaturationBrightness1", Vector3.One),
                v.Vector3("g_vColorTint1", Vector3.One),
                v.Integer("g_nTextureColorTintMode1", 0),
                v.Bool("g_bMaskColorTint1", true),
                mask,
                Vector2.UnitX,
                isGlass || alpha != SurfaceAlpha.Opaque ? AlphaUse.Opacity : AlphaUse.TintMask,
                isGlass ? Channel("TextureGlassMask") : alpha == SurfaceAlpha.Opaque ? null : Channel("TextureTranslucency") ?? new TextureChannel(color, 3),
                isGlass ? GlassRange : FullRange),
            Channel("TextureNormal")?.Texture,
            new SurfaceRecipe(Channel("TextureRoughness"), Vector2.UnitX, Channel("TextureMetalness"), Vector2.UnitX),
            glow > 0f && Channel("TextureSelfIllumMask") is { } glowMask
                ? new GlowRecipe(glowMask, v.Vector3("g_vSelfIllumTint1", Vector3.One), glow, v.Number("g_flSelfIllumAlbedoFactor1", 1f))
                : null,
            Uv(v, Vector4.UnitX, 0f),
            v.Number("g_fVertexColorStrength1", 1f),
            v.Bool("g_bMaskVertexColorTint1", true));
    }

    private static readonly Vector4 FullRange = new(0f, 1f, 0f, 1f);

    /// <summary>The game bends the picture behind glass instead of blending it; where the mask says glass, a fifth of the surface stays.</summary>
    private static readonly Vector4 GlassRange = new(0f, 1f, 1f, 0.2f);

    private static UvRecipe Uv(Values v, Vector4 transform, float planarTiling) => new(
        transform,
        planarTiling,
        v.Integer("g_nScaleTexCoordUByModelScaleAxis", 0),
        v.Integer("g_nScaleTexCoordUByModelScaleOrigin", 0) * 0.5f,
        v.Integer("g_nScaleTexCoordVByModelScaleAxis", 0),
        1f - v.Integer("g_nScaleTexCoordVByModelScaleOrigin", 2) * 0.5f);

    /// <summary>A material's parameters, with the shader's default where the material does not set one.</summary>
    private readonly struct Values(Material material)
    {
        public bool Flag(string name) => material.IntParams.GetValueOrDefault(name) == 1;

        public bool Bool(string name, bool fallback) => material.IntParams.TryGetValue(name, out var value) ? value != 0 : fallback;

        public int Integer(string name, int fallback) => material.IntParams.TryGetValue(name, out var value) ? (int)value : fallback;

        public float Number(string name, float fallback) => material.FloatParams.GetValueOrDefault(name, fallback);

        public Vector4 Vector4(string name, Vector4 fallback) => material.VectorParams.GetValueOrDefault(name, fallback);

        public Vector3 Vector3(string name, Vector3 fallback) => material.VectorParams.TryGetValue(name, out var value) ? value.AsVector3() : fallback;

        public Vector2 Vector2(string name, Vector2 fallback) => material.VectorParams.TryGetValue(name, out var value) ? value.AsVector2() : fallback;

        /// <returns>The texture's path, or an empty text.</returns>
        public string Texture(string name) => material.TextureParams.GetValueOrDefault(name, "");
    }
}
