namespace DeadlockTools.Cli;

/// <summary>Command line: a command, positional values, <c>--flags</c> and <c>--option value</c> pairs.</summary>
internal sealed class CliArgs
{
    private static readonly HashSet<string> OptionsWithValue = ["--game", "--out", "--clips", "--db", "--baseline", "--report-file", "--blender", "--fps", "--bones", "--connection", "--to", "--destination", "--texture-size", "--squares", "--picture", "--group"];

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
          hero <hero>                 Show how the hero was read: meshes, material sections, weapon scores
                                      and the reason for each, body groups, materials.
          props [<word> ...] [--all]  List the creatures, troopers, crates and pickups, with their IDs. Words narrow the
                                      list and search the scenery and building pieces as well (--all: list those too).
          maps                        List the game's maps.
          maps <map> --picture <file> Draw the map in colour from above into a WebP file.
          audio                       List who has voice lines and sounds: heroes, patrons, shopkeepers.
          audio <hero> [<word> ...] [--group kills,pings]
                                      List what a hero says, by group, with the text. Words search the text and
                                      the file names. Groups: conversations, kills, abilities, allies, match, items,
                                      moods, pings, efforts, effects.
          index [--full]              Scan the game archive into the local index and print what changed since
                                      the last scan. Only heroes touched by a change are read again
                                      (--full: read every hero again).
          changes                     Print what the last index scan found, without scanning.
          export <hero> --out <folder> [--clips a,b,c | --no-clips] [--include-hidden] [--keep-every-frame] [--overwrite]
                 [--start-clip] [--rest-weapon] [--send [the options of send]]
                                      Write a glTF package. Without --clips, every graph clip.
                                      Blender shows the hero in the A pose with the weapon and held items hidden
                                      until a clip plays (--rest-weapon: keep them where the game leaves them;
                                      --start-clip: play the start clip instead of the A pose).
                                      --send: then send it to the open Blender, Unreal Engine or Unity, as send does.
          export <prop> --prop --out <folder> [the same options]
                                      The same for a prop, by the ID or name the props command lists. clips <prop>
                                      --prop lists its clips. A crate or a chair has no skeleton in the game and
                                      none in the package.
          export <map> --map --out <folder> [--squares -2..1,0..3] [--texture-size 1024|full] [--overwrite]
               [--send]
                                      A whole map, by the ID or name the maps command lists: its scenery, decals and
                                      breakable boxes with their materials, without lighting. The main map is about
                                      32 million triangles and several gigabytes; it goes to Blender only.
                                      --squares: only some squares of 46 m, columns from west to east, then rows
                                      from south to north; 0,0 lies north-east of the map's origin.
                                      --texture-size: the longest side of its pictures in pixels (default 1024).
          export <hero> --audio --out <folder> [<word> ...] [--group kills,pings] [--wav]
                                      The hero's voice lines and sounds as the game stores them (MP3; --wav: decoded
                                      to WAV), in <folder>/Audio/<hero>/<group>, with a list of what is said.
          send <package folder | manifest.json> [--to blender|unreal|unity] [--fps ask|keep|switch]
               [--bones game|balanced|connected] [--at-cursor] [--keep-timeline] [--destination <folder>]
                                      Send a package to the open Blender (the add-on's listener). It arrives
                                      in its own collection, in the pose the package asks for. --fps: what to do when
                                      the scene already has animation at another frame rate (default: ask).
                                      --bones: the game's own bone directions (default), or turned towards the
                                      next bone, which is easier to pose; the motion stays the same.
                                      --at-cursor: place the hero at the 3D cursor. --keep-timeline: playing a
                                      clip leaves the scene's first and last frame alone.
                                      --to unreal: send it to the open Unreal Engine project instead (the
                                      plugin's listener). The hero becomes a skeletal mesh, a skeleton, materials,
                                      textures and one animation sequence per clip in /Game/DeadlockTools/<hero>
                                      (--destination: another content folder). Sending a hero again updates it.
                                      --to unity: send it to the open Unity project instead (the package's
                                      listener). The hero becomes one prefab with its skeleton, meshes and clips, plus
                                      materials and textures, in Assets/DeadlockTools/<hero> (--destination: another
                                      folder under Assets). Sending a hero again updates it.
          blender status              Show whether a Blender with the add-on is listening.
          blender install [--blender <blender.exe>]
                                      Build the add-on and install it into Blender's user extensions (default:
                                      DEADLOCK_TOOLS_BLENDER, else the newest Blender in Program Files).
          unreal status               Show whether an Unreal Engine project with the plugin is listening.
          unreal install <project.uproject>
                                      Copy the plugin into the project's Plugins folder. It starts with the
                                      editor; nothing is compiled and the project file is not changed.
          unity status                Show whether a Unity project with the package is listening.
          unity install <project folder>
                                      Copy the package into the project's Packages folder. Unity loads it by itself.
          doctor [<hero> ...] [--update-baseline] [--blender <blender.exe>] [--keep | --out <folder>]
                                      Check every released hero: load, count bones and clips, find the weapon,
                                      check textures, test-export one clip and check the package (with
                                      --blender, also import it in Blender). Compares with --baseline
                                      (default baselines/last-good.json) and writes --report-file (default
                                      patch-report.md). --update-baseline accepts a run without failures.
          version                     Print the app and parser versions.

        Options:
          --game <folder>             Use this Deadlock folder instead of asking Steam.
                                      DEADLOCK_TOOLS_GAME_DIR does the same.
          --db <file>                 Index database (default: %LOCALAPPDATA%\{Core.Branding.DataFolderName}\index.db).
          --connection <file>         The add-on's or plugin's connection file (default: blender.json,
                                      unreal.json or unity.json in %LOCALAPPDATA%\{Core.Branding.DataFolderName}).
          --offline                   Do not look for newer overrides.json online.
          --verbose, -v               More output, and the full error report on failure.
          --report                    Print the full error report on failure.

        <hero> is a record ID (hero_haze), the part after hero_ (haze) or the display name (Haze).
        Exit codes: 0 success, 1 success with warnings, 2 failure, 64 bad usage. doctor: 0 clean, 1 warnings, 2 failures.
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
