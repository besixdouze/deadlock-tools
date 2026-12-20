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
