using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Images;
using DeadlockTools.Source2.Vpk;
using SkiaSharp;
using ValveResourceFormat;
using ValveResourceFormat.IO;
using ValveResourceFormat.ResourceTypes;

namespace DeadlockTools.Source2.Textures;

/// <summary>Interface images of the game (hero cards, backgrounds, hand-lettered names), decoded for the app's own interface.</summary>
public sealed class PanoramaImages(GameSession session)
{
    private const string ImagesScheme = "file://{images}/";
    private const string ImagesFolder = "panorama/images/";

    /// <summary>
    /// The compiled resource an interface image path names: Panorama compiles <c>file://{images}/heroes/haze_card.psd</c>
    /// to <c>panorama/images/heroes/haze_card_psd.vtex_c</c> (seen in pak01 of build 6916), so the source extension
    /// joins the name with an underscore. Null for null, empty or other schemes.
    /// </summary>
    public static string? ResourcePath(string? imageUri)
    {
        if (string.IsNullOrWhiteSpace(imageUri) || !imageUri.StartsWith(ImagesScheme, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var relative = imageUri[ImagesScheme.Length..].Replace('\\', '/');
        var slash = relative.LastIndexOf('/');
        var dot = relative.LastIndexOf('.');
        if (dot <= slash + 1 || dot == relative.Length - 1)
        {
            return null;
        }

        return $"{ImagesFolder}{relative[..dot]}_{relative[(dot + 1)..]}.vtex".ToLowerInvariant();
    }

    /// <summary>
    /// The compiled resource a vector image path names: <c>file://{images}/heroes/hero_names/haze.svg</c> compiles to
    /// <c>panorama/images/heroes/hero_names/haze.vsvg_c</c> (pak01, build 6916): the extension changes, the name does
    /// not. Null for null, empty, other schemes or other extensions.
    /// </summary>
    public static string? VectorResourcePath(string? imageUri)
    {
        if (string.IsNullOrWhiteSpace(imageUri) || !imageUri.StartsWith(ImagesScheme, StringComparison.OrdinalIgnoreCase) ||
            !imageUri.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var relative = imageUri[ImagesScheme.Length..^".svg".Length].Replace('\\', '/');
        return relative.Length == 0 || relative.EndsWith('/') ? null : $"{ImagesFolder}{relative}.vsvg".ToLowerInvariant();
    }

    /// <summary>Reads a compiled SVG (the hand-lettered hero names) as filled paths.</summary>
    /// <exception cref="AssetFailureException">The file is missing, is not an SVG, or uses SVG the app does not draw.</exception>
    public VectorGraphic ReadVector(string resourcePath)
    {
        using var resource = session.LoadCompiled(resourcePath);
        if (resource.DataBlock is not Panorama { } panorama || resource.ResourceType != ResourceType.PanoramaVectorGraphic)
        {
            throw new AssetFailureException(FailureKind.UnsupportedFormat, resourcePath, $"{resourcePath} is not a vector image.");
        }

        var result = SvgPaths.Read(System.Text.Encoding.UTF8.GetString(panorama.Data));
        return result.IsSuccess
            ? result.Value
            : throw new AssetFailureException(FailureKind.UnsupportedFormat, resourcePath, $"{resourcePath}: {result.Error}");
    }

    /// <summary>The checksum the game stores for an image, to key a cache by; null when the image is not in pak01.</summary>
    public uint? Checksum(string resourcePath) => session.CompiledChecksum(resourcePath);

    /// <summary>
    /// Decodes an image to PNG, using the smallest mip level at least <paramref name="maxHeight"/> pixels tall and
    /// scaling down from there.
    /// </summary>
    /// <exception cref="AssetFailureException">The image is missing or is not a texture.</exception>
    public byte[] ReadPng(string resourcePath, int maxHeight)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxHeight, 1);

        using var resource = session.LoadCompiled(resourcePath);
        if (resource.DataBlock is not Texture texture)
        {
            throw new AssetFailureException(FailureKind.UnsupportedFormat, resourcePath, $"{resourcePath} is not a texture.");
        }

        var mip = 0u;
        while (mip + 1 < texture.NumMipLevels && (texture.Height >> (int)(mip + 1)) >= maxHeight)
        {
            mip++;
        }

        try
        {
            using var bitmap = texture.GenerateBitmap(mipLevel: mip);
            if (bitmap.Height <= maxHeight)
            {
                return TextureExtract.ToPngImage(bitmap);
            }

            var width = Math.Max(1, (int)Math.Round(bitmap.Width * (double)maxHeight / bitmap.Height));
            using var scaled = bitmap.Resize(bitmap.Info.WithSize(width, maxHeight), new SKSamplingOptions(SKCubicResampler.Mitchell))
                ?? throw new AssetFailureException(FailureKind.ExportConversion, resourcePath, $"{resourcePath} could not be scaled.");
            return TextureExtract.ToPngImage(scaled);
        }
        catch (Exception e) when (e is not AssetFailureException)
        {
            throw new AssetFailureException(FailureKind.ExportConversion, resourcePath, $"{resourcePath} could not be decoded: {e.Message}");
        }
    }
}
