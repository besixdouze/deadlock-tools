using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace DeadlockTools.Core.Images;

/// <summary>
/// A flat vector drawing: filled paths in SVG path syntax inside a view box. The game's hand-lettered hero names
/// (<c>panorama/images/heroes/hero_names/*.vsvg</c>) are SVG documents of white filled paths; the app draws them
/// with its own geometry, tinted, at any size.
/// </summary>
/// <param name="Width">View box width.</param>
/// <param name="Height">View box height.</param>
/// <param name="Paths">The <c>d</c> data of each filled path, in document order.</param>
public sealed record VectorGraphic(double Width, double Height, IReadOnlyList<string> Paths);

/// <summary>
/// Reads the subset of SVG the hero names use: an <c>svg</c> root with a view box, groups, filled <c>path</c>
/// elements, and a clip path in <c>defs</c> (a rectangle the size of the view box in every name seen in build 6916,
/// so it is not applied). Anything else that would draw, or a transform, is reported rather than drawn wrongly.
/// </summary>
public static class SvgPaths
{
    private static readonly HashSet<string> Drawable = ["rect", "circle", "ellipse", "line", "polyline", "polygon", "text", "image", "use"];
    private static readonly HashSet<string> Definitions = ["defs", "clipPath", "mask", "linearGradient", "radialGradient", "style", "title", "desc", "metadata"];

    public static Result<VectorGraphic> Read(string svg)
    {
        XDocument document;
        try
        {
            using var reader = XmlReader.Create(new StringReader(svg), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            document = XDocument.Load(reader);
        }
        catch (XmlException e)
        {
            return Result<VectorGraphic>.Fail($"not valid SVG: {e.Message}");
        }

        var root = document.Root;
        if (root is null || root.Name.LocalName != "svg")
        {
            return Result<VectorGraphic>.Fail("the document is not an svg element");
        }

        if (Size(root) is not ({ } width, { } height))
        {
            return Result<VectorGraphic>.Fail("the svg element has no usable viewBox, width or height");
        }

        var paths = new List<string>();
        foreach (var element in root.Descendants())
        {
            if (element.Ancestors().Any(static a => Definitions.Contains(a.Name.LocalName)) || Definitions.Contains(element.Name.LocalName))
            {
                continue;
            }

            if (element.Attribute("transform") is not null)
            {
                return Result<VectorGraphic>.Fail($"a <{element.Name.LocalName}> has a transform, which the app does not apply");
            }

            var name = element.Name.LocalName;
            if (Drawable.Contains(name))
            {
                return Result<VectorGraphic>.Fail($"it draws a <{name}>, which the app does not draw");
            }

            if (name == "path" && element.Attribute("d")?.Value is { Length: > 0 } data && !string.Equals(Fill(element), "none", StringComparison.OrdinalIgnoreCase))
            {
                paths.Add(data);
            }
        }

        return paths.Count == 0
            ? Result<VectorGraphic>.Fail("it has no filled paths")
            : Result<VectorGraphic>.Ok(new VectorGraphic(width, height, paths));
    }

    /// <summary>The fill an element paints with: its own, else the nearest ancestor's (SVG inheritance).</summary>
    private static string? Fill(XElement element) =>
        element.AncestorsAndSelf().Select(static e => e.Attribute("fill")?.Value).FirstOrDefault(static f => f is not null);

    private static (double?, double?) Size(XElement root)
    {
        if (root.Attribute("viewBox")?.Value is { } box)
        {
            var parts = box.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 4 && Number(parts[2]) is > 0 and var w && Number(parts[3]) is > 0 and var h)
            {
                return (w, h);
            }
        }

        return (Number(root.Attribute("width")?.Value), Number(root.Attribute("height")?.Value)) is (> 0 and var width, > 0 and var height)
            ? (width, height)
            : (null, null);
    }

    private static double? Number(string? text) =>
        double.TryParse(text?.Trim().TrimEnd('x', 'p'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
}
