using System.Text;

namespace DeadlockTools.Core.Diagnostics;

/// <summary>
/// The text behind "Copy a report" when nothing in particular failed: what runs, on what, and what went wrong lately.
/// It names no personal folder, because it is made to be pasted in public.
/// </summary>
public static class DiagnosticsReport
{
    /// <summary>How many of the latest warnings and errors go in.</summary>
    public const int ProblemLimit = 20;

    /// <param name="facts">Labels and values, in order; a fact without a value is left out.</param>
    /// <param name="problems">Warnings and errors from the log, oldest first.</param>
    public static string Build(IReadOnlyList<(string Label, string? Value)> facts, IReadOnlyList<string> problems)
    {
        var text = new StringBuilder();
        text.AppendLine($"{Branding.ProductName} {Branding.AppVersion}");
        foreach (var (label, value) in facts.Where(static f => !string.IsNullOrEmpty(f.Value)))
        {
            text.AppendLine($"{label}: {value}");
        }

        text.AppendLine();
        if (problems.Count == 0)
        {
            text.AppendLine("No warnings or errors since the app started.");
        }
        else
        {
            text.AppendLine(problems.Count > ProblemLimit
                ? $"The latest {ProblemLimit} of {problems.Count} warnings and errors:"
                : $"Warnings and errors since the app started: {problems.Count}");
            foreach (var problem in problems.TakeLast(ProblemLimit))
            {
                text.AppendLine(problem);
            }
        }

        return ErrorReport.HideUserFolder(text.ToString());
    }
}
