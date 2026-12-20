namespace DeadlockTools.Core.Game;

/// <summary>A validated Deadlock install.</summary>
/// <param name="InstallFolder">The Steam app folder, e.g. <c>...\steamapps\common\Deadlock</c>.</param>
/// <param name="ContentFolder"><c>&lt;install&gt;\game\citadel</c>.</param>
/// <param name="PakDirPath">The VPK index, <c>&lt;content&gt;\pak01_dir.vpk</c>.</param>
/// <param name="Build">ClientVersion from steam.inf.</param>
/// <param name="VersionDate">VersionDate from steam.inf, as written there.</param>
/// <param name="SteamLibrary">The steamapps folder of the library holding the game, when found through Steam.</param>
public sealed record GameInstall(
    string InstallFolder,
    string ContentFolder,
    string PakDirPath,
    int Build,
    string? VersionDate,
    string? SteamLibrary);

public interface IGameLocator
{
    /// <summary>Finds the install through Steam's library folders. Null when Steam does not list it.</summary>
    GameInstall? Detect();

    /// <summary>Checks a folder the user picked. Accepts the install folder, its game folder or game\citadel.</summary>
    Result<GameInstall> Validate(string folder);
}
