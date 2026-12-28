using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json.Nodes;
using DeadlockTools.Source2.Export;
using DeadlockTools.Source2.Textures;
using NUnit.Framework;

namespace DeadlockTools.Tests;

/// <summary>Surface colour, painted colour and see-through parts, worked out as the game's pbr.vfx does.</summary>
public class GltfColorTests
{
    private static readonly PngPicture White = Plain(255, 255, 255);
    private static readonly PngPicture Black = Plain(0, 0, 0);
    private string folder = "";

    [SetUp]
    public void MakeFolder() => folder = Directory.CreateTempSubdirectory("dt-colors-").FullName;

    [TearDown]
    public void RemoveFolder() => Directory.Delete(folder, recursive: true);

    [Test]
    public void ATintWorksOnlyWhereItsMaskIs()
    {
        var mask = new PngPicture(2, 1, [0, 0, 0, 255, 255, 255, 255, 255]);
        var result = GltfColors.Correct(White, Vector3.One, Vector3.Zero, new Vector3(1f, 0f, 0f), 0, mask);

        Assert.That(result.Rgba, Is.EqualTo(new byte[] { 255, 255, 255, 255, 255, 0, 0, 255 }));
    }

    [Test]
    public void NoSaturationIsGreyAndBrightnessMultipliesLight()
    {
        var grey = First(GltfColors.Correct(Plain(200, 60, 60), new Vector3(1f, 0f, 1f), Vector3.Zero, Vector3.One, 0, null));
        var (r, _, _) = First(GltfColors.Correct(Plain(100, 100, 100), new Vector3(1f, 1f, 2f), Vector3.Zero, Vector3.One, 0, null));

        Assert.Multiple(() =>
        {
            Assert.That(grey.G, Is.EqualTo(grey.R).Within(1));
            Assert.That(grey.B, Is.EqualTo(grey.R).Within(1));
            Assert.That(r, Is.EqualTo(137).Within(1), "twice the light of 100 is 137, not 200");
        });
    }

    [Test]
    public void PaintIsStoredAsLightAndOnlyUnderTheMask()
    {
        // One corner under the mask, two outside, all painted the same grey (0.5 as the game stores it). The fourth, black
        // corner belongs to another part.
        var gltf = Painted([128, 128, 128, 255, 128, 128, 128, 255, 128, 128, 128, 255, 0, 0, 0, 255], [0.75f, 0.5f, 0.25f, 0.5f, 0.25f, 0.5f, 0.75f, 0.5f]);
        var mask = new PngPicture(2, 1, [0, 0, 0, 255, 255, 255, 255, 255]);
        var warnings = new List<string>();

        Assert.That(GltfColors.UseGameColors(gltf, folder, _ => new GameTexture(mask, Vector3.Zero), warnings, default, out var paint), Is.True);

        var accessor = gltf["accessors"]![(int)gltf["meshes"]![0]!["primitives"]![0]!["attributes"]!["COLOR_0"]!]!;
        var view = gltf["bufferViews"]![(int)accessor["bufferView"]!]!;
        var bytes = File.ReadAllBytes(Path.Combine(folder, "hero.bin"));
        ushort At(int i) => BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan((int)view["byteOffset"]! + i * 2));

        Assert.Multiple(() =>
        {
            Assert.That(warnings, Is.Empty);
            Assert.That((int)accessor["componentType"]!, Is.EqualTo(5123));
            Assert.That(At(0) / 65535f, Is.EqualTo(0.216f).Within(0.002f), "the light of a stored 0.5");
            Assert.That(At(4), Is.EqualTo(65535), "outside the mask nothing is painted");
            Assert.That(At(3), Is.EqualTo(65535));
            Assert.That((int)gltf["buffers"]![0]!["byteLength"]!, Is.EqualTo(bytes.Length));
            Assert.That(paint[0].X, Is.EqualTo((0.216f + 1f + 1f) / 3f).Within(0.002f));
        });
    }

    [Test]
    public void PaintThatChangesNothingIsLeftOut()
    {
        var gltf = Painted([10, 20, 30, 255, 40, 50, 60, 255, 70, 80, 90, 255], [0.5f, 0.5f, 0.5f, 0.5f, 0.5f, 0.5f]);
        Assert.That(GltfColors.UseGameColors(gltf, folder, _ => new GameTexture(Black, Vector3.Zero), [], default, out _), Is.True, "the glTF needs saving");

        Assert.That(gltf["meshes"]![0]!["primitives"]![0]!["attributes"]!["COLOR_0"], Is.Null);
    }

    [Test]
    public void ClearGlassIsNearlyInvisibleAndColouredGlassKeepsItsColour()
    {
        // Dynamo's gun and Danny's lenses.
        var clear = GltfSeeThrough.Glass(Plain(243, 243, 243), White, null, 0f).Rgba;
        var red = GltfSeeThrough.Glass(Plain(255, 88, 82), White, null, 0f).Rgba;

        Assert.Multiple(() =>
        {
            Assert.That(clear[3], Is.EqualTo(38), "15%: enough for a reflection");
            Assert.That(clear[0], Is.LessThan(10), "white glass must not lay white over what is behind it");
            Assert.That(red[3], Is.EqualTo(191), "75%: what is behind still shows");
            Assert.That(red[0], Is.GreaterThan(240));
            Assert.That(red[1], Is.LessThan(50));
        });
    }

    [Test]
    public void MetalAndWhatTheMaskLeavesOutStaySolid()
    {
        var metal = GltfSeeThrough.Glass(Plain(100, 110, 120), White, null, 1f).Rgba;
        var outside = GltfSeeThrough.Glass(Plain(100, 110, 120), Black, null, 0f).Rgba;

        Assert.Multiple(() =>
        {
            Assert.That(metal, Is.EqualTo(new byte[] { 100, 110, 120, 255 }));
            Assert.That(outside, Is.EqualTo(new byte[] { 100, 110, 120, 255 }));
        });
    }

    [Test]
    public void AddedLightCoversOnlyAsMuchAsItGives()
    {
        // A dark part that adds light takes almost nothing away, and full colour times its cover is the same light.
        var (cover, glow) = GltfSeeThrough.Added(Plain(64, 32, 0), Plain(0, 0, 0));

        Assert.Multiple(() =>
        {
            Assert.That(cover.Rgba[0], Is.EqualTo(255));
            Assert.That(cover.Rgba[3] / 255f, Is.EqualTo(0.051f).Within(0.004f));
            Assert.That(glow!.Rgba[..3], Is.EqualTo(new byte[] { 0, 0, 0 }));
        });
    }

    [TestCase(0f, 1f)]
    [TestCase(2f, 0.5f)]
    [TestCase(-1f, 1f / 3f)]
    public void TheFadeWithTheAngleIsItsAverage(float power, float expected) =>
        Assert.That(GltfSeeThrough.AverageFade(power), Is.EqualTo(expected).Within(0.001f));

    [Test]
    public void FaintLensesComeOutFaint()
    {
        // Paige's glasses: white, 30% in the picture, 23% in the material, added to what is behind.
        var lens = Plain(255, 255, 255);
        lens.Rgba[3] = 77;
        lens.Save(Path.Combine(folder, "lens.png"), hasAlpha: true);
        var gltf = JsonNode.Parse("""
            { "images": [{ "uri": "lens.png" }], "textures": [{ "source": 0 }], "materials": [{ "name": "lens.vmat", "alphaMode": "BLEND",
              "pbrMetallicRoughness": { "baseColorTexture": { "index": 0 } },
              "extras": { "vmat": { "ShaderName": "pbr.vfx", "IntParams": { "F_TRANSLUCENT": 1, "F_ADDITIVE_BLEND": 1 }, "FloatParams": { "g_flOpacityScale1": 0.231 } } } }] }
            """)!;
        var warnings = new List<string>();

        Assert.That(GltfSeeThrough.UseGameOpacity(gltf, folder, _ => throw new InvalidDataException("no texture is needed"), warnings, default), Is.True);

        var surface = gltf["materials"]![0]!["pbrMetallicRoughness"]!;
        var file = (string)gltf["images"]![0]!["uri"]!;
        Assert.Multiple(() =>
        {
            Assert.That(warnings, Is.Empty);
            Assert.That((float)surface["baseColorFactor"]![3]!, Is.EqualTo(0.231f).Within(0.001f));
            Assert.That(PngPicture.Load(Path.Combine(folder, file)).Rgba, Is.EqualTo(new byte[] { 255, 255, 255, 77 }));
            Assert.That(File.Exists(Path.Combine(folder, "lens.png")), Is.False, "the picture nothing uses any more is gone");
        });
    }

    /// <summary>A triangle with a painted colour and a place on the texture for each corner. More corners are in the list, but in no triangle.</summary>
    private JsonNode Painted(byte[] colors, float[] places)
    {
        var count = colors.Length / 4;
        float[] corners = [0, 0, 0, 1, 0, 0, 0, 1, 0, 5, 5, 5];
        byte[] bytes = [.. colors, .. places.SelectMany(BitConverter.GetBytes), .. corners[..(count * 3)].SelectMany(BitConverter.GetBytes), 0, 0, 1, 0, 2, 0, 0, 0];
        File.WriteAllBytes(Path.Combine(folder, "hero.bin"), bytes);
        return JsonNode.Parse($$"""
            { "buffers": [{ "uri": "hero.bin", "byteLength": {{bytes.Length}} }],
              "bufferViews": [{ "buffer": 0, "byteLength": {{count * 4}} }, { "buffer": 0, "byteOffset": {{count * 4}}, "byteLength": {{count * 8}} },
                              { "buffer": 0, "byteOffset": {{count * 12}}, "byteLength": {{count * 12}} }, { "buffer": 0, "byteOffset": {{count * 24}}, "byteLength": 6 }],
              "accessors": [{ "bufferView": 0, "componentType": 5121, "normalized": true, "count": {{count}}, "type": "VEC4" },
                            { "bufferView": 1, "componentType": 5126, "count": {{count}}, "type": "VEC2" },
                            { "bufferView": 2, "componentType": 5126, "count": {{count}}, "type": "VEC3" },
                            { "bufferView": 3, "componentType": 5123, "count": 3, "type": "SCALAR" }],
              "meshes": [{ "primitives": [{ "material": 0, "indices": 3, "attributes": { "COLOR_0": 0, "TEXCOORD_0": 1, "POSITION": 2 } }] }],
              "materials": [{ "name": "arm.vmat", "extras": { "vmat": { "ShaderName": "pbr.vfx", "IntParams": { "g_bMaskVertexColorTint1": 1 },
                "TextureParams": { "g_tTintMaskRimLightMask": "mask.vtex" } } } }] }
            """)!;
    }

    private static PngPicture Plain(byte r, byte g, byte b) => new(1, 1, [r, g, b, 255]);

    private static (int R, int G, int B) First(PngPicture picture) => (picture.Rgba[0], picture.Rgba[1], picture.Rgba[2]);
}
