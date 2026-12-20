using DeadlockTools.Source2.Textures;
using NUnit.Framework;

namespace DeadlockTools.Tests;

public class PanoramaImageTests
{
    [TestCase("file://{images}/heroes/haze_card.psd", "panorama/images/heroes/haze_card_psd.vtex")]
    [TestCase("file://{images}/heroes/Haze_SM.PSD", "panorama/images/heroes/haze_sm_psd.vtex")]
    [TestCase("file://{images}/hud/modifiers/haze_fixation.png", "panorama/images/hud/modifiers/haze_fixation_png.vtex")]
    public void SourceExtensionJoinsTheName(string uri, string expected) =>
        Assert.That(PanoramaImages.ResourcePath(uri), Is.EqualTo(expected));

    [TestCase(null)]
    [TestCase("")]
    [TestCase("maps/ui/hero_prefabs/haze.vmap")]
    [TestCase("file://{images}/heroes/noextension")]
    [TestCase("file://{images}/heroes/.psd")]
    public void OtherValuesHaveNoImage(string? uri) =>
        Assert.That(PanoramaImages.ResourcePath(uri), Is.Null);
}

public class HeroArtTests
{
    [TestCase("file://{images}/heroes/hero_names/haze.svg", "panorama/images/heroes/hero_names/haze.vsvg")]
    [TestCase("file://{images}/heroes/hero_names/Mo_Krill.SVG", "panorama/images/heroes/hero_names/mo_krill.vsvg")]
    public void VectorImagesKeepTheirName(string uri, string expected) =>
        Assert.That(PanoramaImages.VectorResourcePath(uri), Is.EqualTo(expected));

    [TestCase(null)]
    [TestCase("file://{images}/heroes/haze_card.psd")]
    [TestCase("file://{images}/heroes/hero_names/.svg")]
    [TestCase("panorama/images/heroes/hero_names/haze.svg")]
    public void OtherValuesHaveNoVectorImage(string? uri) =>
        Assert.That(PanoramaImages.VectorResourcePath(uri), Is.Null);

    // Same shape as the game's stylesheet (minified, one rule per hero class); paths invented for the test.
    private const string BackgroundCss =
        "#CustomHeroBackground{opacity: 1;}#CustomHeroBackground #HeroBackground{width: 100%;background-image: url(\"s2r://panorama/images/heroes/backgrounds/generic_bg_psd.vtex\");background-size: cover;}" +
        ".hero_alpha #CustomHeroBackground #HeroBackground{background-image: url(\"s2r://panorama/images/heroes/backgrounds/first_bg_psd.vtex\");}" +
        ".hero_beta #CustomHeroBackground #HeroBackground{background-image: url(\"s2r://panorama/images/heroes/backgrounds/Second_BG_psd.vtex\");}" +
        ".hero_alpha #CustomHeroBackground #HeroBackground{background-image: url(\"s2r://panorama/images/heroes/backgrounds/later_bg_psd.vtex\");}";

    [Test]
    public void BackgroundsComeFromTheHeroClassRules()
    {
        var map = DeadlockTools.Source2.Heroes.HeroBackgrounds.Parse(BackgroundCss);

        Assert.Multiple(() =>
        {
            Assert.That(map.Default, Is.EqualTo("panorama/images/heroes/backgrounds/generic_bg_psd.vtex"));
            Assert.That(map.ByHero["hero_alpha"], Is.EqualTo("panorama/images/heroes/backgrounds/first_bg_psd.vtex"), "the first rule wins");
            Assert.That(map.ByHero["hero_beta"], Is.EqualTo("panorama/images/heroes/backgrounds/second_bg_psd.vtex"));
            Assert.That(map.ByHero, Has.Count.EqualTo(2));
            Assert.That(map.Problem, Is.Null);
        });
    }

    [Test]
    public void AStylesheetWithoutRulesIsAProblem() =>
        Assert.That(DeadlockTools.Source2.Heroes.HeroBackgrounds.Parse("#Other{color: red;}").Problem, Does.Contain("no hero background rules"));
}

public class SvgPathTests
{
    [Test]
    public void FilledPathsInsideTheViewBox()
    {
        const string svg = """
            <svg width="200" height="50" viewBox="0 0 200 50" fill="none" xmlns="http://www.w3.org/2000/svg">
            <g clip-path="url(#c)">
            <path d="M0 0L10 0L10 10Z" fill="white"/>
            <path d="M20 0L30 0L30 10Z" fill="white"/>
            <path d="M40 0L50 0" />
            </g>
            <defs><clipPath id="c"><rect width="200" height="50" fill="white"/></clipPath></defs>
            </svg>
            """;

        var result = DeadlockTools.Core.Images.SvgPaths.Read(svg);

        Assert.That(result.IsSuccess, Is.True, result.Error);
        Assert.Multiple(() =>
        {
            Assert.That(result.Value!.Width, Is.EqualTo(200));
            Assert.That(result.Value.Height, Is.EqualTo(50));
            // The third path inherits fill="none" from the root, so it draws nothing; the clip rectangle is a definition.
            Assert.That(result.Value.Paths, Is.EqualTo(new[] { "M0 0L10 0L10 10Z", "M20 0L30 0L30 10Z" }));
        });
    }

    [TestCase("""<svg viewBox="0 0 10 10"><circle r="4" fill="white"/></svg>""", "circle")]
    [TestCase("""<svg viewBox="0 0 10 10"><path d="M0 0L1 1Z" fill="white" transform="scale(2)"/></svg>""", "transform")]
    [TestCase("""<svg><path d="M0 0L1 1Z" fill="white"/></svg>""", "viewBox")]
    [TestCase("""<svg viewBox="0 0 10 10"><path d="M0 0L1 1Z" fill="none"/></svg>""", "no filled paths")]
    [TestCase("""<html/>""", "not an svg")]
    [TestCase("""<svg""", "not valid SVG")]
    public void WhatTheAppCannotDrawIsReported(string svg, string reason)
    {
        var result = DeadlockTools.Core.Images.SvgPaths.Read(svg);
        Assert.That(result.Error, Does.Contain(reason));
    }
}
