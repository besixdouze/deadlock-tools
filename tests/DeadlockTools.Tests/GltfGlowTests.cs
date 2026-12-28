using System.Numerics;
using System.Text.Json.Nodes;
using DeadlockTools.Source2.Export;
using DeadlockTools.Source2.Textures;
using NUnit.Framework;

namespace DeadlockTools.Tests;

/// <summary>The light of glowing materials, worked out as the game's pbr.vfx does.</summary>
public class GltfGlowTests
{
    private static readonly PngPicture White = Plain(255, 255, 255);
    private static readonly PngPicture Green = Plain(96, 190, 101); // the colour of Viscous's body

    [Test]
    public void AFaintGlowTakesTheSurfacesColour()
    {
        // Viscous's body: a white mask, a white tint and a strength of 0.02. It used to come out as full white.
        var (r, g, b) = First(GltfGlow.Light(White, Green, Vector3.One, new(Vector3.One, 0.02f, 1f, Vector3.One)).Light);

        Assert.Multiple(() =>
        {
            Assert.That(g, Is.InRange(20, 30));
            Assert.That(r, Is.LessThan(g));
            Assert.That(b, Is.LessThan(g));
        });
    }

    [Test]
    public void AStrongGlowThatIgnoresTheSurfaceIsTheTint()
    {
        // Drifter's head: strength 10, no surface colour in it. Light above 1 does not fit into a picture.
        Assert.That(First(GltfGlow.Light(White, Green, Vector3.One, new(Vector3.UnitX, 10f, 0f, Vector3.One)).Light), Is.EqualTo((255, 0, 0)));
    }

    [Test]
    public void AStrongGlowOfTheSurfaceIsItsColour()
    {
        Assert.That(First(GltfGlow.Light(White, Green, Vector3.One, new(Vector3.One, 1f, 1f, Vector3.One)).Light), Is.EqualTo((96, 190, 101)));
    }

    [Test]
    public void AStrongGlowKeepsItsHueAndLightsUpADarkSurface()
    {
        // Kelvin's backpack: strength 10 on a dark surface.
        var dark = Plain(40, 60, 80);
        var once = First(GltfGlow.Light(White, dark, Vector3.One, new(Vector3.One, 1f, 1f, Vector3.One)).Light);
        var (r, g, b) = First(GltfGlow.Light(White, dark, Vector3.One, new(Vector3.One, 1000f, 1f, Vector3.One)).Light);

        Assert.Multiple(() =>
        {
            Assert.That(once, Is.EqualTo((40, 60, 80)));
            Assert.That(b, Is.EqualTo(255));
            Assert.That(r, Is.LessThan(g));
            Assert.That(g, Is.LessThan(b));
        });
    }

    [Test]
    public void NothingGlowsWhereTheMaskIsBlack()
    {
        var mask = new PngPicture(2, 1, [0, 0, 0, 255, 255, 255, 255, 255]);
        var light = GltfGlow.Light(mask, Green, Vector3.One, new(Vector3.One, 1f, 1f, Vector3.One)).Light;

        Assert.That(light.Rgba, Is.EqualTo(new byte[] { 0, 0, 0, 255, 96, 190, 101, 255 }));
    }

    [Test]
    public void TheLargerPictureSetsTheSize()
    {
        var color = new PngPicture(2, 2, [255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 255, 255, 255, 255]);
        var light = GltfGlow.Light(White, color, Vector3.One, new(Vector3.One, 1f, 1f, Vector3.One)).Light;

        Assert.Multiple(() =>
        {
            Assert.That((light.Width, light.Height), Is.EqualTo((2, 2)));
            Assert.That(light.Rgba, Is.EqualTo(color.Rgba));
        });
    }

    [Test]
    public void TheGlowTakesThePlaceOfTheSurfacesOwnColour()
    {
        // The liquid in Harrow's syringe: orange, under a red glow. Lit from outside it stayed orange.
        var (_, surface) = GltfGlow.Light(White, Plain(255, 136, 0), Vector3.One, new(new Vector3(1f, 0.231373f, 0f), 7.143f, 1f, Vector3.One));
        var (r, g, b) = First(surface!);

        Assert.That(r, Is.EqualTo(255));
        Assert.That(g, Is.LessThan(70));
        Assert.That(b, Is.Zero);
    }

    [Test]
    public void ASurfaceTheGlowLeavesAloneIsNotWrittenAgain()
    {
        var black = new PngPicture(2, 1, [0, 0, 0, 255, 0, 0, 0, 255]);

        Assert.Multiple(() =>
        {
            Assert.That(GltfGlow.Light(black, Green, Vector3.One, new(Vector3.UnitX, 10f, 0f, Vector3.One)).Surface, Is.Null, "nothing glows");
            Assert.That(GltfGlow.Light(White, Green, Vector3.One, new(Vector3.One, 1f, 1f, Vector3.One)).Surface, Is.Null, "the glow has the surface's colour");
        });
    }

    [Test]
    public void AddedLightIsCutOffInsteadOfKeepingItsHue()
    {
        // Infernus's flames: orange and ten times as strong, so red and green are both at their most.
        var glow = new GltfGlow.Glow(new Vector3(0.835f, 0.431f, 0f), 10f, 0f, Vector3.One);

        Assert.Multiple(() =>
        {
            Assert.That(First(GltfGlow.Light(White, Green, Vector3.One, glow with { IsAdded = true }).Light), Is.EqualTo((255, 255, 0)));
            Assert.That(First(GltfGlow.Light(White, Green, Vector3.One, glow).Light).G, Is.LessThan(200));
        });
    }

    [Test]
    public void TheTintOfTheEdgesIsAveraged()
    {
        var olive = new Vector3(0.2f, 0.2f, 0.1f);

        Assert.Multiple(() =>
        {
            Assert.That(GltfGlow.AverageEdge(Vector3.One, 5f, Vector2.UnitY), Is.EqualTo(Vector3.One));
            // To the power 1 the middle counts for the integral of 2c * c, two thirds.
            Assert.That(GltfGlow.AverageEdge(Vector3.Zero, 1f, Vector2.UnitY).X, Is.EqualTo(2f / 3f).Within(0.001f));
            // Mirage's lamp turns the range around: the tint is in the middle, so it is most of what shows.
            Assert.That(GltfGlow.AverageEdge(olive, 4.505f, new Vector2(0.109f, 0.043f)).X, Is.InRange(0.4f, 0.55f));
        });
    }

    [Test]
    public void ATextureRepeatsAsOftenAsTheGameSays()
    {
        var stripes = new PngPicture(2, 2, [255, 0, 10, 255, 0, 255, 20, 255, 0, 0, 30, 255, 9, 9, 40, 255]);
        var game = JsonNode.Parse("""
            { "IntParams": { "F_ENABLE_TEXTURE_TRANSFORMS": 1 }, "VectorParams": { "g_vAlbedoTexcoordScale1": [2, 0.5, 0, 0], "g_vNormalTexcoordOffset1": [0.5, 0, 0, 0] } }
            """)!;
        var (color, normal) = (TexturePlace.Of(game, "Albedo"), TexturePlace.Of(game, "Normal"));
        var wide = GltfRepeats.Repeat(stripes, color, color);
        var moved = GltfRepeats.Repeat(stripes, normal, TexturePlace.Same);

        Assert.Multiple(() =>
        {
            Assert.That(TexturePlace.Of(game, "SelfIllum"), Is.EqualTo(TexturePlace.Same));
            Assert.That((color.IsWhole, normal.IsWhole), Is.EqualTo((false, true)));
            Assert.That((wide.Width, wide.Height), Is.EqualTo((4, 1)));
            Assert.That(wide.Rgba[..4], Is.EqualTo(wide.Rgba[8..12]), "the second time looks like the first");
            Assert.That(wide.Rgba[0], Is.Not.EqualTo(wide.Rgba[4]));
            Assert.That(moved.Rgba[..3], Is.EqualTo(new byte[] { 0, 255, 10 }), "moved by half, but blue, the metal, stays");
        });
    }

    [Test]
    public void ThePackageGetsThePictureAndLosesTheMask()
    {
        var folder = Directory.CreateTempSubdirectory("deadlock-tools-glow-").FullName;
        try
        {
            White.Save(Path.Combine(folder, "mask.png"), hasAlpha: false);
            Green.Save(Path.Combine(folder, "body color.png"), hasAlpha: false);
            var gltf = JsonNode.Parse("""
                {
                  "images": [{ "uri": "mask.png" }, { "uri": "body%20color.png" }],
                  "textures": [{ "source": 0, "sampler": 0 }, { "source": 1, "sampler": 0 }],
                  "materials": [
                    { "name": "body", "emissiveTexture": { "index": 0 }, "emissiveFactor": [1, 1, 1],
                      "pbrMetallicRoughness": { "baseColorTexture": { "index": 1 } },
                      "extras": { "vmat": { "ShaderName": "pbr.vfx", "VectorParams": { "g_vSelfIllumTint1": [1, 1, 1, 0] },
                                            "FloatParams": { "g_flSelfIllumScale1": 1, "g_flSelfIllumAlbedoFactor1": 1 } } } },
                    { "name": "coat", "pbrMetallicRoughness": { "baseColorTexture": { "index": 1 } } }
                  ]
                }
                """)!;
            var warnings = new List<string>();

            Assert.That(GltfGlow.UseGameLight(gltf, folder, new Dictionary<int, Vector3>(), warnings, default), Is.EqualTo(1));

            string File(JsonNode? use) => Uri.UnescapeDataString((string)gltf["images"]![(int)gltf["textures"]![(int)use!["index"]!]!["source"]!]!["uri"]!);
            var (body, coat) = (gltf["materials"]![0]!, gltf["materials"]![1]!);
            var glow = File(body["emissiveTexture"]);
            Assert.Multiple(() =>
            {
                Assert.That(warnings, Is.Empty);
                Assert.That(First(PngPicture.Load(Path.Combine(folder, glow))), Is.EqualTo((96, 190, 101)));
                Assert.That(File(body["pbrMetallicRoughness"]!["baseColorTexture"]), Is.EqualTo("body color.png"));
                Assert.That(File(coat["pbrMetallicRoughness"]!["baseColorTexture"]), Is.EqualTo("body color.png"));
                Assert.That(Directory.GetFiles(folder).Select(Path.GetFileName), Is.EquivalentTo(new[] { "body color.png", glow }));
                Assert.That(gltf["images"]!.AsArray(), Has.Count.EqualTo(2));
            });
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    private static PngPicture Plain(byte r, byte g, byte b) => new(1, 1, [r, g, b, 255]);

    private static (int R, int G, int B) First(PngPicture picture) => (picture.Rgba[0], picture.Rgba[1], picture.Rgba[2]);
}
