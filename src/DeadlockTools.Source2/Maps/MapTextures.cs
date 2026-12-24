using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Maps;
using SkiaSharp;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.Serialization.VfxEval;
using ValveResourceFormat.TextureDecoders;
using ValveResourceFormat.Utils;

namespace DeadlockTools.Source2.Maps;

/// <summary>A colour ready for glTF: a picture, or one plain colour when the picture would be a single shade.</summary>
/// <param name="File">Relative to the package, or null for a plain colour.</param>
/// <param name="Plain">Linear RGB and opacity. All ones beside a picture.</param>
/// <param name="MaskAverage">How much of the surface takes the tint, 0 to 1.</param>
/// <param name="MaskInAlpha">The picture's alpha holds the tint mask.</param>
internal sealed record BakedColor(string? File, Vector4 Plain, float MaskAverage, bool MaskInAlpha);

/// <param name="File">Green roughness, blue metalness; null when both are plain numbers.</param>
internal sealed record BakedSurface(string? File, float Roughness, float Metalness);

/// <param name="Tint">Linear, at most 1.</param>
internal sealed record BakedGlow(string? File, Vector3 Tint, float Strength);

/// <summary>
/// Writes a map's pictures: colour with the game's correction and tint applied, normals, roughness and metalness, glow.
/// Every recipe is written once, whatever number of materials use it. Safe to call from several threads.
/// </summary>
internal sealed class MapTextures(MapArchive archive, string packageFolder, int sizeLimit)
{
    public const string FolderName = "textures";

    /// <summary>Channels within this many of 255 steps of each other are one shade.</summary>
    private const int Flat = 2;

    private static readonly float[] ToLinear = [.. Enumerable.Range(0, 256).Select(static i => ColorSpace.SrgbGammaToLinear(new Vector3(i / 255f)).X)];
    private static readonly byte[] ToGamma = [.. Enumerable.Range(0, 65536).Select(static i => (byte)MathF.Round(Math.Clamp(ColorSpace.SrgbLinearToGamma(new Vector3(i / 65535f)).X, 0f, 1f) * 255f))];

    private readonly ConcurrentDictionary<object, Lazy<object?>> baked = new();
    private readonly ConcurrentDictionary<string, string> problems = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, float> averages = new(StringComparer.OrdinalIgnoreCase);
    private int written;

    public int Written => written;

    public IEnumerable<string> Problems => problems.OrderBy(static p => p.Key, StringComparer.OrdinalIgnoreCase).Select(static p => p.Value);

    public BakedColor Color(ColorRecipe recipe) =>
        (BakedColor)Once(recipe, () => BakeColor(recipe))!;

    /// <returns>Null when the surface is flat.</returns>
    public string? Normal(string? texture) =>
        string.IsNullOrEmpty(texture) ? null : (string?)Once(("normal", texture), () => BakeNormal(texture));

    public BakedSurface Surface(SurfaceRecipe recipe) =>
        (BakedSurface)Once(recipe, () => BakeSurface(recipe))!;

    /// <returns>Null when nothing glows.</returns>
    public BakedGlow? Glow(GlowRecipe recipe, ColorRecipe color) =>
        (BakedGlow?)Once((recipe, color), () => BakeGlow(recipe, color));

    /// <summary>The average of a texture's red channel, 0 to 1, or 0.5 when there is none.</summary>
    public float AverageRed(string? texture) => string.IsNullOrEmpty(texture) ? 0.5f : averages.GetOrAdd(texture, path =>
        Decode(path, 64) is { } image ? (float)Channel(image, 0).Average(static b => (double)b) / 255f : 0.5f);

    private object? Once(object key, Func<object?> bake) => baked.GetOrAdd(key, _ => new Lazy<object?>(bake)).Value;

    private BakedColor BakeColor(ColorRecipe recipe)
    {
        if (Decode(recipe.Texture, sizeLimit) is not { } image)
        {
            return new BakedColor(null, new Vector4(ColorSpace.SrgbGammaToLinear(recipe.Tint), 1f), 1f, false);
        }

        // Both functions hand back the matrix the shader multiplies from the right; turned around it suits Vector3.Transform.
        var corrects = recipe.ContrastSaturationBrightness != Vector3.One;
        var correct = corrects
            ? Matrix4x4.Transpose(VfxEvalFunctions.MatrixColorCorrect2(recipe.ContrastSaturationBrightness, image.Average))
            : Matrix4x4.Identity;
        var tints = recipe.Tint != Vector3.One || recipe.TintMode == 2;
        var tint = tints
            ? Matrix4x4.Transpose(VfxEvalFunctions.MatrixColorTint3(ColorSpace.SrgbGammaToLinear(recipe.Tint), 0.85f, recipe.TintMode))
            : Matrix4x4.Identity;

        var mask = Channel(recipe.Mask, image, recipe.MaskContrast);
        var maskAverage = mask is null ? 1f : (float)mask.Average(static b => (double)b) / 255f;
        var maskIsFlat = mask is null || IsFlat(mask);

        byte[]? opacity = null;
        if (recipe.Alpha == AlphaUse.Opacity && Channel(recipe.Opacity, image, Vector2.UnitX) is { } raw)
        {
            var (inLow, inHigh, outLow, outHigh) = (recipe.AlphaRange.X, recipe.AlphaRange.Y, recipe.AlphaRange.Z, recipe.AlphaRange.W);
            var table = new byte[256];
            for (var i = 0; i < 256; i++)
            {
                var t = inHigh > inLow ? Math.Clamp((i / 255f - inLow) / (inHigh - inLow), 0f, 1f) : i / 255f >= inHigh ? 1f : 0f;
                table[i] = (byte)MathF.Round(Math.Clamp(float.Lerp(outLow, outHigh, t), 0f, 1f) * 255f);
            }

            opacity = Array.ConvertAll(raw, b => table[b]);
        }

        var alpha = opacity ?? (recipe.Alpha == AlphaUse.TintMask && !maskIsFlat ? mask : null);
        var source = image.Rgba;
        var result = new byte[source.Length];
        for (int i = 0, p = 0; i < source.Length; i += 4, p++)
        {
            if (corrects || tints)
            {
                var color = new Vector3(ToLinear[source[i]], ToLinear[source[i + 1]], ToLinear[source[i + 2]]);
                if (corrects)
                {
                    color = Vector3.Clamp(Vector3.Transform(color, correct), Vector3.Zero, Vector3.One);
                }

                if (tints)
                {
                    var amount = recipe.TintIsMasked && mask is not null ? mask[p] / 255f : 1f;
                    color = Vector3.Clamp(Vector3.Lerp(color, Vector3.Transform(color, tint), amount), Vector3.Zero, Vector3.One);
                }

                result[i] = ToGamma[(int)(color.X * 65535f)];
                result[i + 1] = ToGamma[(int)(color.Y * 65535f)];
                result[i + 2] = ToGamma[(int)(color.Z * 65535f)];
            }
            else
            {
                result[i] = source[i];
                result[i + 1] = source[i + 1];
                result[i + 2] = source[i + 2];
            }

            result[i + 3] = alpha?[p] ?? 255;
        }

        if (Enumerable.Range(0, 4).All(c => IsFlat(result, c, 4)))
        {
            return new BakedColor(null, new Vector4(ToLinear[result[0]], ToLinear[result[1]], ToLinear[result[2]], result[3] / 255f), maskAverage, false);
        }

        var plain = !corrects && !tints && opacity is null;
        return new BakedColor(Write(recipe.Texture, plain ? "" : recipe.ToString(), image.Width, image.Height, result, alpha is not null), Vector4.One, maskAverage, opacity is null && alpha is not null);
    }

    /// <summary>A window's front, middle and room as one picture, and the light that comes out of it.</summary>
    public (BakedColor Color, BakedGlow? Glow) Window(WindowRecipe recipe) =>
        ((BakedColor, BakedGlow?))Once(recipe, () => BakeWindow(recipe))!;

    private (BakedColor Color, BakedGlow? Glow) BakeWindow(WindowRecipe recipe)
    {
        if (Decode(recipe.Front.Color, sizeLimit) is not { } front)
        {
            return (new BakedColor(null, Vector4.One, 1f, false), null);
        }

        var pixels = front.Width * front.Height;
        var frontColor = PaneColor(recipe.Front, front, front);
        var middleColor = PaneColor(recipe.Middle, Decode(recipe.Middle.Color, sizeLimit), front);
        var backColor = PaneColor(recipe.Back, Decode(recipe.Back.Color, sizeLimit), front);
        var frontMask = PaneMask(recipe.Front, front);
        var middleMask = PaneMask(recipe.Middle, front);

        // The names and the order of these steps are the shader's (environment_parallax_layered).
        var tint2 = MathF.Pow(2f, recipe.Middle.Glow) * ColorSpace.SrgbGammaToLinear(recipe.Middle.GlowTint);
        var tint3 = MathF.Pow(2f, recipe.Back.Glow) * ColorSpace.SrgbGammaToLinear(recipe.Back.GlowTint);
        var light2 = recipe.Middle.Glow * Luma(tint2);
        var light3 = recipe.Back.Glow * Luma(tint3);

        var albedo = new Vector3[pixels];
        var light = new Vector3[pixels];
        var strongest = 0f;
        for (var p = 0; p < pixels; p++)
        {
            var mask1 = frontMask[p] / 255f;
            var mask2 = middleMask[p] / 255f;
            var color = Vector3.Lerp(Vector3.Lerp(backColor[p].AsVector3(), middleColor[p].AsVector3(), mask2), frontColor[p].AsVector3(), mask1);
            var behind1 = 1f - mask1;
            var behind2 = 1f - mask2;
            var room = behind1 * behind2;
            var emissive2 = light2 * middleColor[p].W * behind1;
            var emissive3 = light3 * backColor[p].W * behind2;
            color = Vector3.Lerp(color, tint2 * color, (1f - room) * Math.Clamp(emissive2, 0f, 1f));
            color = Vector3.Lerp(color, tint3 * color, room * Math.Clamp(emissive3, 0f, 1f));
            var illumination = float.Lerp(behind1 * emissive2, emissive3, room);

            albedo[p] = Vector3.Clamp(color, Vector3.Zero, Vector3.One);
            light[p] = Vector3.Max(color * illumination, Vector3.Zero);
            strongest = Math.Max(strongest, Math.Max(light[p].X, Math.Max(light[p].Y, light[p].Z)));
        }

        var tinted = new byte[pixels * 4];
        var glowing = new byte[pixels * 4];
        for (int i = 0, p = 0; p < pixels; i += 4, p++)
        {
            Put(tinted, i, albedo[p]);
            tinted[i + 3] = frontMask[p];
            if (strongest > 0f)
            {
                Put(glowing, i, light[p] / strongest);
                glowing[i + 3] = 255;
            }
        }

        var maskIsFlat = IsFlat(frontMask);
        var name = "window " + recipe;
        var color1 = new BakedColor(Write(recipe.Front.Color, name, front.Width, front.Height, tinted, hasAlpha: !maskIsFlat), Vector4.One, (float)frontMask.Average(static b => (double)b) / 255f, !maskIsFlat);
        var glow = strongest > 0.01f
            ? new BakedGlow(Write(recipe.Front.Color, "light " + name, front.Width, front.Height, glowing, hasAlpha: false), Vector3.One, strongest)
            : null;
        return (color1, glow);
    }

    private static float Luma(Vector3 color) => Vector3.Dot(color, new Vector3(0.2126f, 0.7152f, 0.0722f));

    private static void Put(byte[] pixels, int at, Vector3 linear)
    {
        pixels[at] = ToGamma[(int)(linear.X * 65535f)];
        pixels[at + 1] = ToGamma[(int)(linear.Y * 65535f)];
        pixels[at + 2] = ToGamma[(int)(linear.Z * 65535f)];
    }

    /// <summary>A pane's corrected linear colour and its alpha, at the front picture's size. On UVs of its own only its average can be used.</summary>
    private static Vector4[] PaneColor(WindowPane pane, Image? image, Image size)
    {
        var result = new Vector4[size.Width * size.Height];
        if (image is null)
        {
            return result;
        }

        var correct = pane.ContrastSaturationBrightness == Vector3.One
            ? Matrix4x4.Identity
            : Matrix4x4.Transpose(VfxEvalFunctions.MatrixColorCorrect2(pane.ContrastSaturationBrightness, image.Average));
        var channels = Enumerable.Range(0, 4).Select(c => Fit(image, c, size)).ToArray();
        for (var p = 0; p < result.Length; p++)
        {
            var color = Vector3.Transform(new Vector3(ToLinear[channels[0][p]], ToLinear[channels[1][p]], ToLinear[channels[2][p]]), correct);
            result[p] = new Vector4(Vector3.Clamp(color, Vector3.Zero, Vector3.One), channels[3][p] / 255f);
        }

        if (pane.OwnUv)
        {
            var sum = Vector4.Zero;
            foreach (var value in result)
            {
                sum += value;
            }

            Array.Fill(result, sum / result.Length);
        }

        return result;
    }

    private byte[] PaneMask(WindowPane pane, Image size)
    {
        var mask = pane.Mask is { Texture.Length: > 0 } m && Decode(m.Texture, sizeLimit) is { } image
            ? Fit(image, m.Channel, size)
            : [.. Enumerable.Repeat((byte)255, size.Width * size.Height)];
        if (pane.OwnUv)
        {
            Array.Fill(mask, (byte)mask.Average(static b => (double)b));
        }

        return mask;
    }

    private string? BakeNormal(string texture)
    {
        if (Decode(texture, sizeLimit) is not { } image || (IsFlat(image.Rgba, 0, 4) && IsFlat(image.Rgba, 1, 4)))
        {
            return null;
        }

        var result = (byte[])image.Rgba.Clone();
        for (var i = 3; i < result.Length; i += 4)
        {
            result[i] = 255;
        }

        return Write(texture, "", image.Width, image.Height, result, hasAlpha: false);
    }

    private BakedSurface BakeSurface(SurfaceRecipe recipe)
    {
        var rough = recipe.Roughness is { Texture.Length: > 0 } r ? Decode(r.Texture, sizeLimit) : null;
        var metal = recipe.Metalness is { Texture.Length: > 0 } m ? Decode(m.Texture, sizeLimit) : null;
        var main = rough ?? metal;
        if (main is null)
        {
            return new BakedSurface(null, recipe.PlainRoughness, recipe.PlainMetalness);
        }

        // The larger of the two decides the size, so neither loses detail.
        if (rough is not null && metal is not null && metal.Width * metal.Height > rough.Width * rough.Height && !IsFlat(metal.Rgba, recipe.Metalness!.Value.Channel, 4))
        {
            main = metal;
        }

        var roughness = rough is null ? null : Contrast(Fit(rough, recipe.Roughness!.Value.Channel, main), recipe.RoughnessContrast);
        var metalness = metal is null ? null : Contrast(Fit(metal, recipe.Metalness!.Value.Channel, main), recipe.MetalnessContrast);
        var flatRoughness = roughness is null || IsFlat(roughness);
        var flatMetalness = metalness is null || IsFlat(metalness);
        if (flatRoughness && flatMetalness)
        {
            return new BakedSurface(null, roughness is null ? recipe.PlainRoughness : roughness[0] / 255f, metalness is null ? recipe.PlainMetalness : metalness[0] / 255f);
        }

        var result = new byte[main.Width * main.Height * 4];
        for (int i = 0, p = 0; i < result.Length; i += 4, p++)
        {
            result[i] = 255;
            result[i + 1] = roughness?[p] ?? (byte)(recipe.PlainRoughness * 255f);
            result[i + 2] = metalness?[p] ?? (byte)(recipe.PlainMetalness * 255f);
            result[i + 3] = 255;
        }

        var name = (recipe.Roughness ?? recipe.Metalness)!.Value.Texture;
        return new BakedSurface(Write(name, "surface " + recipe, main.Width, main.Height, result, hasAlpha: false), 1f, 1f);
    }

    private BakedGlow? BakeGlow(GlowRecipe recipe, ColorRecipe color)
    {
        if (recipe.Strength <= 0f || recipe.Mask.Texture.Length == 0 || Decode(recipe.Mask.Texture, sizeLimit) is not { } maskImage)
        {
            return null;
        }

        var strongest = Math.Max(1f, Math.Max(recipe.Tint.X, Math.Max(recipe.Tint.Y, recipe.Tint.Z)));
        var tint = recipe.Tint / strongest;
        var strength = recipe.Strength * strongest;

        var mask = Channel(maskImage, recipe.Mask.Channel);
        if (mask.Max() <= Flat)
        {
            return null;
        }

        var takesColor = recipe.AlbedoFactor > 0f && Decode(color.Texture, sizeLimit) is not null;
        if (!takesColor && IsFlat(mask))
        {
            return new BakedGlow(null, tint * (mask[0] / 255f), strength);
        }

        // The glow is the surface's own colour where the mask lets it through.
        var colorImage = takesColor ? Decode(color.Texture, sizeLimit)! : maskImage;
        if (takesColor)
        {
            mask = Fit(maskImage, recipe.Mask.Channel, colorImage);
        }

        var result = new byte[colorImage.Width * colorImage.Height * 4];
        for (int i = 0, p = 0; i < result.Length; i += 4, p++)
        {
            var surface = takesColor
                ? new Vector3(ToLinear[colorImage.Rgba[i]], ToLinear[colorImage.Rgba[i + 1]], ToLinear[colorImage.Rgba[i + 2]])
                : Vector3.One;
            var glow = Vector3.Lerp(Vector3.One, surface, recipe.AlbedoFactor) * (mask[p] / 255f);
            result[i] = ToGamma[(int)(glow.X * 65535f)];
            result[i + 1] = ToGamma[(int)(glow.Y * 65535f)];
            result[i + 2] = ToGamma[(int)(glow.Z * 65535f)];
            result[i + 3] = 255;
        }

        return new BakedGlow(Write(recipe.Mask.Texture, "glow " + recipe + color.Texture, colorImage.Width, colorImage.Height, result, hasAlpha: false), tint, strength);
    }

    /// <summary>A decoded texture: normals as glTF wants them, roughness in the alpha of the game's combined textures.</summary>
    private sealed record Image(int Width, int Height, byte[] Rgba, Vector3 Average);

    private Image? Decode(string path, int limit)
    {
        if (path.Length == 0)
        {
            return null;
        }

        try
        {
            using var resource = archive.Load(path);
            if (resource.DataBlock is not Texture texture)
            {
                problems[path] = $"{path} did not load as a texture.";
                return null;
            }

            var level = MapRules.HalvingsFor(texture.Width, texture.Height, limit, texture.NumMipLevels);
            using var bitmap = texture.GenerateBitmap(mipLevel: (uint)level, decodeFlags: TextureCodec.Auto | TextureCodec.ForceLDR);
            var rgba = new byte[bitmap.Width * bitmap.Height * 4];
            var pixels = bitmap.GetPixelSpan();
            for (var y = 0; y < bitmap.Height; y++)
            {
                var row = pixels.Slice(y * bitmap.RowBytes, bitmap.Width * 4);
                var target = rgba.AsSpan(y * bitmap.Width * 4, bitmap.Width * 4);
                for (var i = 0; i < row.Length; i += 4)
                {
                    target[i] = row[i + 2];
                    target[i + 1] = row[i + 1];
                    target[i + 2] = row[i];
                    target[i + 3] = row[i + 3];
                }
            }

            return new Image(bitmap.Width, bitmap.Height, rgba, texture.Reflectivity.AsVector3());
        }
        catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException)
        {
            problems[path] = e is AssetFailureException failure
                ? $"Texture {path}: {FailureKinds.Describe(failure.Kind)}. {failure.Message}"
                : $"Texture {path} could not be converted to PNG ({FailureKinds.Describe(FailureKind.ExportConversion)}): {e.Message}";
            return null;
        }
    }

    private byte[]? Channel(TextureChannel? source, Image size, Vector2 contrast)
    {
        if (source is not { Texture.Length: > 0 } channel || Decode(channel.Texture, sizeLimit) is not { } image)
        {
            return null;
        }

        return Contrast(Fit(image, channel.Channel, size), contrast);
    }

    private static byte[] Channel(Image image, int channel)
    {
        var result = new byte[image.Width * image.Height];
        for (int i = channel, p = 0; p < result.Length; i += 4, p++)
        {
            result[p] = image.Rgba[i];
        }

        return result;
    }

    /// <summary>One channel at another picture's size, blended between its texels.</summary>
    private static byte[] Fit(Image image, int channel, Image size)
    {
        if (image.Width == size.Width && image.Height == size.Height)
        {
            return Channel(image, channel);
        }

        var result = new byte[size.Width * size.Height];
        for (var y = 0; y < size.Height; y++)
        {
            var v = Math.Clamp((y + 0.5f) * image.Height / size.Height - 0.5f, 0f, image.Height - 1);
            var y0 = (int)v;
            var y1 = Math.Min(y0 + 1, image.Height - 1);
            for (var x = 0; x < size.Width; x++)
            {
                var u = Math.Clamp((x + 0.5f) * image.Width / size.Width - 0.5f, 0f, image.Width - 1);
                var x0 = (int)u;
                var x1 = Math.Min(x0 + 1, image.Width - 1);
                float At(int px, int py) => image.Rgba[(py * image.Width + px) * 4 + channel];
                result[y * size.Width + x] = (byte)MathF.Round(float.Lerp(float.Lerp(At(x0, y0), At(x1, y0), u - x0), float.Lerp(At(x0, y1), At(x1, y1), u - x0), v - y0));
            }
        }

        return result;
    }

    private static byte[] Contrast(byte[] values, Vector2 contrastBrightness)
    {
        if (contrastBrightness == Vector2.UnitX)
        {
            return values;
        }

        var table = new byte[256];
        for (var i = 0; i < 256; i++)
        {
            table[i] = (byte)MathF.Round(Math.Clamp((i / 255f - 0.5f + contrastBrightness.Y) * contrastBrightness.X + 0.5f, 0f, 1f) * 255f);
        }

        return Array.ConvertAll(values, b => table[b]);
    }

    private static bool IsFlat(byte[] values, int start = 0, int step = 1)
    {
        var (low, high) = (values[start], values[start]);
        for (var i = start; i < values.Length; i += step)
        {
            low = Math.Min(low, values[i]);
            high = Math.Max(high, values[i]);
            if (high - low > Flat)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Named after the game's texture; a recipe that changes it adds a short code, so two versions never share a file.</summary>
    private string Write(string texture, string recipe, int width, int height, byte[] rgba, bool hasAlpha)
    {
        var name = Path.GetFileNameWithoutExtension(texture);
        if (recipe.Length > 0)
        {
            name += "_" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(recipe)))[..6];
        }

        var relative = $"{FolderName}/{name}.png";
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, hasAlpha ? SKAlphaType.Unpremul : SKAlphaType.Opaque));
        Marshal.Copy(rgba, 0, bitmap.GetPixels(), rgba.Length);
        using var pixels = bitmap.PeekPixels();
        using var data = pixels.Encode(new SKPngEncoderOptions(SKPngEncoderFilterFlags.Sub | SKPngEncoderFilterFlags.Up, 4))
            ?? throw new InvalidDataException("the PNG encoder refused the picture.");
        using (var stream = File.Create(Path.Combine(packageFolder, FolderName, name + ".png")))
        {
            data.SaveTo(stream);
        }

        Interlocked.Increment(ref written);
        return relative;
    }
}
