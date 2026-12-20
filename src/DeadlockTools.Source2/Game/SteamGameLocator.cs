using DeadlockTools.Core;
using DeadlockTools.Core.Game;
using ValveResourceFormat.IO;

namespace DeadlockTools.Source2;

/// <summary>Finds Deadlock through Steam's library folders, including libraries on other drives.</summary>
public sealed class SteamGameLocator : IGameLocator
{
    public GameInstall? Detect()
    {
        if (GameFolderLocator.FindSteamGameByAppId(SteamInf.AppId) is not { } game)
        {
            return null;
        }

        var result = Validate(game.GamePath);
        return result.IsSuccess ? result.Value with { SteamLibrary = game.SteamPath } : null;
    }

    public Result<GameInstall> Validate(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            return Result<GameInstall>.Fail($"The folder \"{folder}\" does not exist.");
        }

        var full = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        // Accept the install folder, its "game" folder, or "game\citadel".
        string[] candidates =
        [
            full,
            Path.GetDirectoryName(full) ?? full,
            Path.GetDirectoryName(Path.GetDirectoryName(full) ?? full) ?? full,
        ];

        foreach (var install in candidates)
        {
            var content = Path.Combine(install, SteamInf.ContentRelativePath);
            var pak = Path.Combine(content, SteamInf.PakDirFileName);
            var inf = Path.Combine(content, SteamInf.FileName);

            if (!File.Exists(pak))
            {
                continue;
            }

            if (!File.Exists(inf))
            {
                return Result<GameInstall>.Fail($"Found {pak} but not {inf}, so the game build is unknown. Verify the game files in Steam.");
            }

            var values = SteamInf.Parse(File.ReadAllText(inf));
            if (SteamInf.ReadBuild(values) is not { } build)
            {
                return Result<GameInstall>.Fail($"{inf} has no ClientVersion line.");
            }

            return Result<GameInstall>.Ok(new GameInstall(install, content, pak, build, values.GetValueOrDefault("VersionDate"), null));
        }

        return Result<GameInstall>.Fail($"\"{folder}\" is not a Deadlock install: no {SteamInf.ContentRelativePath}\\{SteamInf.PakDirFileName} inside it.");
    }
}
