using System.Text;

namespace DeadlockTools.Core.Diagnostics;

/// <summary>The text behind "Copy report": enough to reproduce a failure without the user's machine.</summary>
public static class ErrorReport
{
    public static string Build(Exception error, int? gameBuild, string parserVersion, string? context = null)
    {
        var text = new StringBuilder();
        var kind = error is AssetFailureException asset ? asset.Kind : (FailureKind?)null;

        text.AppendLine($"{Branding.ProductName} {Branding.AppVersion}");
        text.AppendLine($"Game build: {gameBuild?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown"}");
        text.AppendLine($"Parser: {parserVersion}");
        text.AppendLine($"OS: {Environment.OSVersion}");
        if (context is not null)
        {
            text.AppendLine($"While: {context}");
        }

        if (error is AssetFailureException failure)
        {
            text.AppendLine($"Asset: {failure.AssetPath}");
        }

        if (kind is { } k)
        {
            text.AppendLine($"Kind: {FailureKinds.Describe(k)}");
            text.AppendLine($"Usual fix: {FailureKinds.Remedy(k)}");
        }

        text.AppendLine();
        text.AppendLine(error.ToString());
        return text.ToString();
    }
}
