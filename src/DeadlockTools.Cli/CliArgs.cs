namespace DeadlockTools.Cli;

/// <summary>Command line: a command, positional values, <c>--flags</c> and <c>--option value</c> pairs.</summary>
internal sealed class CliArgs
{
    private static readonly HashSet<string> OptionsWithValue = ["--game", "--out", "--clips"];

    private readonly Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> flags = new(StringComparer.OrdinalIgnoreCase);

    public string? Command { get; private set; }
    public List<string> Positional { get; } = [];
    public bool Verbose => Has("--verbose") || Has("-v");

    public static string Usage => $"""
        {Core.Branding.ProductName} {Core.Branding.AppVersion} ({Core.Branding.Disclaimer})

        Usage: {Core.Branding.ExeName} <command> [options]

        Commands:
          detect                      Find the Deadlock install and print its build.
          heroes [--all]              List released heroes (--all: every record, with its state).
          clips <hero> [--unreferenced]
                                      List the clips the hero's animation graphs use.
          export <hero> --out <folder> [--clips a,b,c] [--include-hidden] [--keep-every-frame] [--overwrite]
                                      Write a glTF package for Blender. Without --clips, every graph clip.
          version                     Print the app and parser versions.

        Options:
          --game <folder>             Use this Deadlock folder instead of asking Steam.
                                      DEADLOCK_TOOLS_GAME_DIR does the same.
          --verbose, -v               More output, and the full error report on failure.
          --report                    Print the full error report on failure.

        <hero> is a record ID (hero_haze), the part after hero_ (haze) or the display name (Haze).
        Exit codes: 0 success, 1 success with warnings, 2 failure, 64 bad usage.
        """;

    public static CliArgs Parse(string[] args)
    {
        var result = new CliArgs();

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (OptionsWithValue.Contains(arg))
            {
                if (i + 1 >= args.Length)
                {
                    throw new UsageException($"{arg} needs a value.");
                }

                result.values[arg] = args[++i];
            }
            else if (arg.StartsWith('-') && result.Command is not null)
            {
                result.flags.Add(arg);
            }
            else if (result.Command is null)
            {
                result.Command = arg.ToLowerInvariant();
            }
            else
            {
                result.Positional.Add(arg);
            }
        }

        return result;
    }

    public string? Value(string option) => values.GetValueOrDefault(option);

    public bool Has(string flag) => flags.Contains(flag);
}
