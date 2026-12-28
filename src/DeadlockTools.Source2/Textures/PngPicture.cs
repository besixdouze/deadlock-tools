using System.Numerics;
using System.Runtime.InteropServices;
using SkiaSharp;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.TextureDecoders;
using ValveResourceFormat.Utils;

namespace DeadlockTools.Source2.Textures;

/// <summary>The pixels of a PNG file as they are stored: four bytes each, opacity not multiplied in.</summary>
internal sealed record PngPicture(int Width, int Height, byte[] Rgba)
{
    private static readonly float[] ToLinear = [.. Enumerable.Range(0, 256).Select(static i => ColorSpace.SrgbGammaToLinear(new Vector3(i / 255f)).X)];

    /// <summary>The colour stored at a byte offset, as light.</summary>
    public Vector3 Linear(int at) => new(ToLinear[Rgba[at]], ToLinear[Rgba[at + 1]], ToLinear[Rgba[at + 2]]);

    /// <summary>Writes light into a picture's bytes. What does not fit between 0 and 1 is cut off.</summary>
    public static void Store(byte[] rgba, int at, Vector3 linear, float opacity)
    {
        var stored = ColorSpace.SrgbLinearToGamma(Vector3.Clamp(linear, Vector3.Zero, Vector3.One));
        rgba[at] = (byte)MathF.Round(stored.X * 255f);
        rgba[at + 1] = (byte)MathF.Round(stored.Y * 255f);
        rgba[at + 2] = (byte)MathF.Round(stored.Z * 255f);
        rgba[at + 3] = (byte)MathF.Round(Math.Clamp(opacity, 0f, 1f) * 255f);
    }

    /// <summary>The byte offset of the pixel at a place on the surface, 0 to 1 from the top left. The picture repeats outside.</summary>
    public int At(float u, float v)
    {
        var x = Math.Min((int)((u - MathF.Floor(u)) * Width), Width - 1);
        var y = Math.Min((int)((v - MathF.Floor(v)) * Height), Height - 1);
        return (y * Width + x) * 4;
    }

    /// <summary>A picture of the same size, each pixel made from its place (0 to 1 from the top left), its light and its opacity.</summary>
    public PngPicture Map(Func<float, float, Vector3, float, (Vector3 Light, float Opacity)> make)
    {
        var result = new byte[Rgba.Length];
        Parallel.For(0, Height, y =>
        {
            for (var x = 0; x < Width; x++)
            {
                var at = (y * Width + x) * 4;
                var (light, opacity) = make((x + 0.5f) / Width, (y + 0.5f) / Height, Linear(at), Rgba[at + 3] / 255f);
                Store(result, at, light, opacity);
            }
        });
        return new PngPicture(Width, Height, result);
    }

    /// <summary>A texture of the game at its full size.</summary>
    public static PngPicture Decode(Texture texture)
    {
        using var bitmap = texture.GenerateBitmap(decodeFlags: TextureCodec.Auto | TextureCodec.ForceLDR);
        var rgba = new byte[bitmap.Width * bitmap.Height * 4];
        var pixels = bitmap.GetPixelSpan();
        for (var y = 0; y < bitmap.Height; y++)
        {
            var row = pixels.Slice(y * bitmap.RowBytes, bitmap.Width * 4);
            for (var i = 0; i < row.Length; i += 4)
            {
                var at = y * bitmap.Width * 4 + i;
                (rgba[at], rgba[at + 1], rgba[at + 2], rgba[at + 3]) = (row[i + 2], row[i + 1], row[i], row[i + 3]);
            }
        }

        return new PngPicture(bitmap.Width, bitmap.Height, rgba);
    }

    public static PngPicture Load(string path)
    {
        using var codec = SKCodec.Create(path) ?? throw new InvalidDataException($"{Path.GetFileName(path)} is not a picture.");
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using var bitmap = new SKBitmap(info);
        var result = codec.GetPixels(info, bitmap.GetPixels());
        if (result != SKCodecResult.Success)
        {
            throw new InvalidDataException($"{Path.GetFileName(path)} could not be read ({result}).");
        }

        var rgba = new byte[info.BytesSize];
        Marshal.Copy(bitmap.GetPixels(), rgba, 0, rgba.Length);
        return new PngPicture(info.Width, info.Height, rgba);
    }

    public void Save(string path, bool hasAlpha)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(Width, Height, SKColorType.Rgba8888, hasAlpha ? SKAlphaType.Unpremul : SKAlphaType.Opaque));
        Marshal.Copy(Rgba, 0, bitmap.GetPixels(), Rgba.Length);
        using var pixels = bitmap.PeekPixels();
        using var data = pixels.Encode(new SKPngEncoderOptions(SKPngEncoderFilterFlags.Sub | SKPngEncoderFilterFlags.Up, 4))
            ?? throw new InvalidDataException("the PNG encoder refused the picture.");
        using var stream = File.Create(path);
        data.SaveTo(stream);
    }
}
