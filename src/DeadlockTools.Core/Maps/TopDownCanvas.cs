using System.Numerics;

namespace DeadlockTools.Core.Maps;

/// <summary>A surface's colours: a small picture that repeats, sRGB with opacity.</summary>
/// <param name="Cutoff">Texels less opaque than this are holes; 0 for a surface without holes.</param>
public sealed record SurfacePicture(int Width, int Height, byte[] Rgba, float Cutoff = 0f)
{
    public static SurfacePicture Plain(byte red, byte green, byte blue) => new(1, 1, [red, green, blue, 255]);
}

/// <param name="Position">In game units: x east, y north, z up.</param>
/// <param name="Tint">Linear, multiplies the picture.</param>
public readonly record struct GroundCorner(Vector3 Position, Vector3 Normal, Vector2 Uv, Vector3 Tint);

/// <summary>
/// Draws triangles as seen from straight above, without perspective, and lights the result: a map as a picture. The
/// highest surface at a place wins, whatever the order, so several threads may draw at once. Surfaces that face down
/// are not drawn, as in the game: under a ceiling without a roof the room shows.
/// </summary>
public sealed class TopDownCanvas
{
    /// <summary>Every pixel of the picture is this many squared while drawing, for smooth edges.</summary>
    private const int Samples = 2;

    private const int DepthSteps = (1 << 24) - 2;

    /// <summary>From where the sun shines: the north-west, as maps are drawn, and high enough to reach into the streets.</summary>
    private static readonly Vector2 SunFrom = Vector2.Normalize(new Vector2(-0.75f, 1f));
    private const float SunSlope = 1.9f;
    private static readonly Vector3 SunColor = new(1.75f, 1.56f, 1.28f);
    private static readonly Vector3 SkyColor = new(1.02f, 1.12f, 1.32f);

    private static readonly float[] ToLinear = [.. Enumerable.Range(0, 256).Select(static i => i <= 10 ? i / 255f / 12.92f : MathF.Pow((i / 255f + 0.055f) / 1.055f, 2.4f))];
    private static readonly byte[] ToGamma = [.. Enumerable.Range(0, 4096).Select(static i => (byte)MathF.Round((i / 4095f <= 0.0031308f ? i / 4095f * 12.92f : 1.055f * MathF.Pow(i / 4095f, 1f / 2.4f) - 0.055f) * 255f))];

    private readonly float west;
    private readonly float north;
    private readonly float floor;
    private readonly float ceiling;
    private readonly float perUnit;
    private readonly int fineWidth;
    private readonly int fineHeight;

    /// <summary>Height (24 bits, 0 is nothing), colour (24, sRGB) and the normal's x and y (8 each): one number, so that one exchange keeps them together.</summary>
    private readonly ulong[] pixels;

    /// <param name="height">Of the picture, in pixels. Its width follows from the ground it covers.</param>
    /// <param name="floor">The lowest and the highest place that matters; what is outside is drawn at that height.</param>
    public TopDownCanvas(float west, float south, float east, float north, int height, float floor, float ceiling)
    {
        if (!(east > west) || !(north > south) || !(ceiling > floor))
        {
            throw new ArgumentException("The canvas covers no ground.");
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        (this.west, this.north, this.floor, this.ceiling) = (west, north, floor, ceiling);
        Height = height;
        Width = Math.Max(1, (int)MathF.Round(height * (east - west) / (north - south)));
        (fineWidth, fineHeight) = (Width * Samples, Height * Samples);
        perUnit = fineHeight / (north - south);
        pixels = new ulong[(long)fineWidth * fineHeight];
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Draws a triangle whose corners go counter-clockwise when it faces the viewer.</summary>
    public void Draw(in GroundCorner a, in GroundCorner b, in GroundCorner c, SurfacePicture surface) => Fill(a, b, c, surface, reach: 0f);

    /// <summary>
    /// Lays a see-through triangle over what is drawn, where that is no further than <paramref name="reach"/> units
    /// above or below it: a decal. Call it after everything else.
    /// </summary>
    public void Cover(in GroundCorner a, in GroundCorner b, in GroundCorner c, SurfacePicture surface, float reach) => Fill(a, b, c, surface, reach);

    private Vector2 Place(Vector3 position) => new((position.X - west) * perUnit, (north - position.Y) * perUnit);

    private void Fill(in GroundCorner a, in GroundCorner b, in GroundCorner c, SurfacePicture surface, float reach)
    {
        var (pa, pb, pc) = (Place(a.Position), Place(b.Position), Place(c.Position));
        // Rows go down where north goes up, so what goes counter-clockwise on the ground has a negative area here.
        var area = ((pb.X - pa.X) * (pc.Y - pa.Y)) - ((pb.Y - pa.Y) * (pc.X - pa.X));
        if (!(area < -1e-6f))
        {
            return;
        }

        var low = Vector2.Min(pa, Vector2.Min(pb, pc));
        var high = Vector2.Max(pa, Vector2.Max(pb, pc));
        var left = Math.Max(0, (int)MathF.Ceiling(low.X - 0.5f));
        var right = Math.Min(fineWidth - 1, (int)MathF.Floor(high.X - 0.5f));
        var top = Math.Max(0, (int)MathF.Ceiling(low.Y - 0.5f));
        var bottom = Math.Min(fineHeight - 1, (int)MathF.Floor(high.Y - 0.5f));
        for (var y = top; y <= bottom; y++)
        {
            for (var x = left; x <= right; x++)
            {
                var p = new Vector2(x + 0.5f, y + 0.5f);
                var wa = (((pc.X - pb.X) * (p.Y - pb.Y)) - ((pc.Y - pb.Y) * (p.X - pb.X))) / area;
                var wb = (((pa.X - pc.X) * (p.Y - pc.Y)) - ((pa.Y - pc.Y) * (p.X - pc.X))) / area;
                var wc = 1f - wa - wb;
                if (wa < 0f || wb < 0f || wc < 0f)
                {
                    continue;
                }

                var z = (a.Position.Z * wa) + (b.Position.Z * wb) + (c.Position.Z * wc);
                var depth = Depth(z);
                ref var pixel = ref pixels[((long)y * fineWidth) + x];
                if (reach == 0f && depth <= pixel >> 40)
                {
                    continue;
                }

                var texel = Texel(surface, (a.Uv * wa) + (b.Uv * wb) + (c.Uv * wc));
                var opacity = surface.Rgba[texel + 3] / 255f;
                if (opacity < surface.Cutoff)
                {
                    continue;
                }

                var color = new Vector3(ToLinear[surface.Rgba[texel]], ToLinear[surface.Rgba[texel + 1]], ToLinear[surface.Rgba[texel + 2]]) * ((a.Tint * wa) + (b.Tint * wb) + (c.Tint * wc));
                if (reach == 0f)
                {
                    Raise(ref pixel, (ulong)depth << 40 | Pack(color) << 16 | PackNormal((a.Normal * wa) + (b.Normal * wb) + (c.Normal * wc)));
                }
                else
                {
                    Blend(ref pixel, z, reach, color, opacity);
                }
            }
        }
    }

    private uint Depth(float z) => 1 + (uint)(Math.Clamp((z - floor) / (ceiling - floor), 0f, 1f) * DepthSteps);

    private float HeightOf(ulong pixel) => floor + ((float)((pixel >> 40) - 1) / DepthSteps * (ceiling - floor));

    private static int Texel(SurfacePicture surface, Vector2 uv)
    {
        var x = (int)((uv.X - MathF.Floor(uv.X)) * surface.Width);
        var y = (int)((uv.Y - MathF.Floor(uv.Y)) * surface.Height);
        // A UV that is not a number, or rounds up to a whole one, stays inside the picture.
        return ((Math.Clamp(y, 0, surface.Height - 1) * surface.Width) + Math.Clamp(x, 0, surface.Width - 1)) * 4;
    }

    private static void Raise(ref ulong pixel, ulong value)
    {
        var seen = Volatile.Read(ref pixel);
        while (value > seen)
        {
            var before = Interlocked.CompareExchange(ref pixel, value, seen);
            if (before == seen)
            {
                return;
            }

            seen = before;
        }
    }

    private void Blend(ref ulong pixel, float z, float reach, Vector3 color, float opacity)
    {
        var seen = Volatile.Read(ref pixel);
        while (seen != 0 && MathF.Abs(HeightOf(seen) - z) <= reach)
        {
            var before = Interlocked.CompareExchange(ref pixel, (seen & ~0xFFFFFF0000UL) | Pack(Vector3.Lerp(Unpack(seen), color, opacity)) << 16, seen);
            if (before == seen)
            {
                return;
            }

            seen = before;
        }
    }

    private static ulong Pack(Vector3 linear)
    {
        linear = Vector3.Clamp(linear, Vector3.Zero, Vector3.One) * 4095f;
        return (ulong)ToGamma[(int)linear.X] << 16 | (ulong)ToGamma[(int)linear.Y] << 8 | ToGamma[(int)linear.Z];
    }

    private static Vector3 Unpack(ulong pixel) => new(ToLinear[(byte)(pixel >> 32)], ToLinear[(byte)(pixel >> 24)], ToLinear[(byte)(pixel >> 16)]);

    /// <summary>A normal's x and y. Its z follows, because only what faces up is drawn.</summary>
    private static ulong PackNormal(Vector3 normal)
    {
        var length = normal.Length();
        normal = length > 1e-6f ? normal / length : Vector3.UnitZ;
        return (ulong)(byte)MathF.Round((normal.X + 1f) * 127f) << 8 | (byte)MathF.Round((normal.Y + 1f) * 127f);
    }

    private static Vector3 Normal(ulong pixel)
    {
        var (x, y) = (((byte)(pixel >> 8) / 127f) - 1f, ((byte)pixel / 127f) - 1f);
        return new Vector3(x, y, MathF.Sqrt(MathF.Max(0f, 1f - (x * x) - (y * y))));
    }

    /// <summary>The finished picture: sRGB with opacity (not premultiplied), clear where the map has nothing.</summary>
    public byte[] Finish(CancellationToken ct = default)
    {
        var heights = new float[Width * Height];
        var parallel = new ParallelOptions { CancellationToken = ct };
        Parallel.For(0, Height, parallel, y =>
        {
            for (var x = 0; x < Width; x++)
            {
                heights[(y * Width) + x] = Highest(x, y);
            }
        });

        var highest = heights.Max();
        var result = new byte[Width * Height * 4];
        Parallel.For(0, Height, parallel, y =>
        {
            for (var x = 0; x < Width; x++)
            {
                Light(heights, highest, x, y, result.AsSpan(((y * Width) + x) * 4, 4));
            }
        });

        return result;
    }

    private float Highest(int x, int y)
    {
        var highest = 0UL;
        for (var i = 0; i < Samples * Samples; i++)
        {
            highest = Math.Max(highest, Sample(x, y, i));
        }

        return highest == 0 ? floor : HeightOf(highest);
    }

    private ulong Sample(int x, int y, int i) => pixels[((long)((y * Samples) + (i / Samples)) * fineWidth) + (x * Samples) + (i % Samples)];

    private void Light(float[] heights, float highest, int x, int y, Span<byte> into)
    {
        var covered = 0;
        var sum = Vector3.Zero;
        var (sun, sky) = (0f, 0f);
        var toSun = Vector3.Normalize(new Vector3(SunFrom, SunSlope));
        for (var i = 0; i < Samples * Samples; i++)
        {
            var pixel = Sample(x, y, i);
            if (pixel == 0)
            {
                continue;
            }

            if (covered++ == 0)
            {
                (sun, sky) = (Sun(heights, highest, x, y), Sky(heights, x, y));
            }

            var normal = Normal(pixel);
            var light = (SunColor * (sun * MathF.Max(0f, Vector3.Dot(normal, toSun)))) + (SkyColor * (sky * (0.6f + (0.4f * normal.Z))));
            sum += Unpack(pixel) * light;
        }

        if (covered == 0)
        {
            return;
        }

        // Bright roofs are held back a little instead of cut off at white.
        var color = sum / covered;
        color /= Vector3.One + (color * 0.35f);
        var packed = Pack(color);
        into[0] = (byte)(packed >> 16);
        into[1] = (byte)(packed >> 8);
        into[2] = (byte)packed;
        into[3] = (byte)(covered * 255 / (Samples * Samples));
    }

    /// <summary>How much of the sun reaches a place past what stands between, 0 to 1.</summary>
    private float Sun(float[] heights, float highest, int x, int y)
    {
        var here = heights[(y * Width) + x];
        var unit = Samples / perUnit;
        var light = 1f;
        for (var far = 1.5f; light > 0f; far += 1f + (far * 0.004f))
        {
            var ray = here + (far * unit * SunSlope);
            var (px, py) = (x + (SunFrom.X * far), y - (SunFrom.Y * far));
            if (ray > highest || px < 0f || py < 0f || px >= Width - 1 || py >= Height - 1)
            {
                break;
            }

            // Between the pixels, so that a straight wall throws a straight shadow; what is far throws a softer one.
            var (left, top) = ((int)px, (int)py);
            var at = (top * Width) + left;
            var above = float.Lerp(
                float.Lerp(heights[at], heights[at + 1], px - left),
                float.Lerp(heights[at + Width], heights[at + Width + 1], px - left),
                py - top) - ray;
            light = MathF.Min(light, 0.5f - (above / (unit * (2f + (far * 0.08f)))));
        }

        return Math.Clamp(light, 0f, 1f);
    }

    /// <summary>How much of the sky a place sees, 0 to 1: streets between tall houses are darker than roofs.</summary>
    private float Sky(float[] heights, int x, int y)
    {
        const int directions = 12;
        var here = heights[(y * Width) + x];
        var unit = Samples / perUnit;
        var open = 0f;
        for (var d = 0; d < directions; d++)
        {
            var (sin, cos) = MathF.SinCos((d + 0.5f) * MathF.Tau / directions);
            var steepest = 0f;
            for (var far = 1.5f; far * unit < 1100f; far *= 1.8f)
            {
                var (px, py) = ((int)MathF.Round(x + (cos * far)), (int)MathF.Round(y + (sin * far)));
                if (px < 0 || py < 0 || px >= Width || py >= Height)
                {
                    break;
                }

                steepest = MathF.Max(steepest, (heights[(py * Width) + px] - here) / (far * unit));
            }

            open += 1f - (steepest / MathF.Sqrt(1f + (steepest * steepest)));
        }

        return open / directions;
    }
}
