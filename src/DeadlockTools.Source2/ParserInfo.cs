using System.Reflection;

namespace DeadlockTools.Source2;

/// <summary>The parsing library in use, for reports and the diagnostics screen.</summary>
public static class ParserInfo
{
    public static string Name => "ValveResourceFormat";

    public static string Version { get; } =
        typeof(ValveResourceFormat.Resource).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? typeof(ValveResourceFormat.Resource).Assembly.GetName().Version?.ToString()
        ?? "unknown";

    public static string Description => $"{Name} {Version}";
}
