using System.Globalization;
using System.Text;
using Avalonia.Data.Converters;

namespace DeadlockTools.App.Views;

/// <summary>
/// Lets a long path wrap at its separators. Text layout breaks a line at spaces and after "/", but not after "\" or
/// "+", so a Windows path or two graph names joined by "+" that are wider than their panel were cut in the middle of a
/// word. This adds an invisible break point (U+200B) after each "\", "/" and "+". Not after "_": a folder or clip name
/// stays in one piece. For display only: never copy the result, copy the source text.
/// </summary>
public sealed class SoftBreaks : IValueConverter
{
    public const char BreakPoint = '\u200B';

    public static readonly SoftBreaks Instance = new();

    public static string Add(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? "";
        }

        var result = new StringBuilder(text.Length + 16);
        for (var i = 0; i < text.Length; i++)
        {
            result.Append(text[i]);
            if (text[i] is '\\' or '/' or '+' && i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1]))
            {
                result.Append(BreakPoint);
            }
        }

        return result.ToString();
    }

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => Add(value as string);

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        (value as string)?.Replace(BreakPoint.ToString(), "", StringComparison.Ordinal);
}
