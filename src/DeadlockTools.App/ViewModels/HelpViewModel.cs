using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeadlockTools.App.Services;
using DeadlockTools.Core;
using DeadlockTools.Core.Blender;
using DeadlockTools.Core.Unity;
using DeadlockTools.Core.Unreal;

namespace DeadlockTools.App.ViewModels;

/// <summary>A key or mouse action and what it does.</summary>
public sealed record HelpKey(string Keys, string What);

/// <summary>Keys that belong to one place in the app.</summary>
public sealed record HelpKeyGroup(string Where, IReadOnlyList<HelpKey> Keys);

/// <summary>A problem and what to do about it.</summary>
public sealed record HelpAnswer(string Problem, string Answer);

/// <summary>A folder or file the app uses, with a button that opens it.</summary>
public sealed record HelpPlace(string What, string Path);

/// <summary>The Help page: first steps, keys, where files go, and what to do when something is wrong.</summary>
public sealed partial class HelpViewModel(AppServices services, MainViewModel main) : ObservableObject
{
    public string Intro => $"How {Branding.ProductName} works, and what to do when something does not.";

    public IReadOnlyList<string> Steps { get; } =
    [
        "Open Characters and choose a hero, Props for creatures, weapons, crates, pickups and scenery, or Maps for the places. The preview uses the game's own models and clips, read from your install.",
        "Audio has what every hero says, with the text: click a line to hear it, and export one line, a search or everything as MP3 or WAV.",
        "Click a clip's name to play it. Tick the clips you want to export, or use a preset such as Essentials.",
        "Press Export to write the files, or Send to Blender when Blender is open with the add-on. The add-on is under Plugins.",
        "For Unreal Engine or Unity, install the plugin into your project from Plugins and open the project: the button then sends the model there.",
        $"In Blender, press N in the 3D view and open the {Branding.ProductName} tab: it lists the clips, plays them and shows or hides the weapon.",
    ];

    // Read when the page first shows: the sidebar is complete by then.
    public IReadOnlyList<HelpKeyGroup> KeyGroups => field ??=
    [
        new("Anywhere",
        [
            new(main.NavItems.Count < 10 ? $"Ctrl+1 to Ctrl+{main.NavItems.Count}" : "Ctrl+1 to Ctrl+9, Ctrl+0", main.NavItems.Count > 10 ? "The first ten pages of the sidebar, from the top" : "The pages of the sidebar, from the top"),
            new("Ctrl+comma", "Settings"),
            new("F1", "This page"),
        ]),
        new("Characters",
        [
            new("Ctrl+F", "Search heroes"),
            new("Arrow keys, Enter", "Move between heroes, open one"),
        ]),
        new("Props",
        [
            new("Ctrl+F", "Search props by name, kind or folder"),
            new("Arrow keys, Enter", "Move between props, open one"),
        ]),
        new("Maps",
        [
            new("Click, drag", "Pick squares on the picture; starting on a picked one clears"),
            new("Arrow keys, Space", "Move between squares, pick one"),
        ]),
        new("Audio",
        [
            new("Ctrl+F", "Search what is said, and what it is for"),
            new("Arrow keys", "Move between lines"),
            new("Space, Enter", "Play or pause the line"),
        ]),
        new("Hero or prop page",
        [
            new("Space", "Play or pause"),
            new("Comma, period", "One frame back or forward"),
            new("Home", "Frame the whole model"),
            new("Ctrl+F", "Search clips"),
            new("Esc", "Back to the list"),
        ]),
        new("3D preview",
        [
            new("Drag, arrow keys", "Turn around the model"),
            new("Right-drag, Shift+arrow keys", "Move the view sideways"),
            new("Wheel, plus and minus", "Closer or further"),
        ]),
    ];

    public IReadOnlyList<HelpAnswer> Answers { get; } =
    [
        new("The game is not found", "Open Settings, Installation, and choose the Deadlock folder: the one that holds the game folder."),
        new("Send to Blender does not appear", $"Blender {AddonInstaller.MinimumBlender} or newer must be open with the add-on enabled. Install the add-on from Plugins, then restart Blender."),
        new("Send to Unreal Engine does not appear", $"The project must be open in Unreal Engine with the plugin in its Plugins folder. Install it from Plugins, then restart the editor. Tested with Unreal Engine {UnrealPluginInstaller.TestedEngine}."),
        new("Send to Unity does not appear", $"The project must be open in Unity with the package in its Packages folder. Install it from Plugins, then click into the editor so it loads. Tested with Unity {UnityPackageInstaller.TestedEditors}."),
        new("The weapon or a held item is missing in Blender", "It is hidden in the A pose, where the game leaves many of them at the feet. Play a clip, or turn on Weapon and held items in the A pose under Export options."),
        new("The bones look scattered in Blender", "They are the game's own directions. Choose Balanced or Connected under Export options; the motion stays the same."),
        new("A hero stopped working after a game update", "The game's files changed. Check Updates in the sidebar, then send a report if there is no new version yet."),
        new("A clip says it is not in the game", "The game's animation data names that clip, but Valve has not put its file in the game. ui_hero_reveal is one: 31 heroes name it and none has it. If a patch adds it, it appears here by itself."),
        new("A prop has no animations or bones", "Then the game gives it none: a crate is one still mesh. Creatures, troopers and bosses have both."),
        new("Where is a hero's gun by itself?", "On the Props page under Weapons and held items, with things like Mina's umbrella. After a new install or a game update they appear when the scan on Home is done. Infernus, Calico and Drifter shoot with their hands and have none."),
        new("A line on the Audio page has no text", "The game has no subtitle for it: grunts, pain and other sounds without words, and a few lines Valve has not written out."),
        new("Blender runs out of memory with a map", "Pick only the squares you need on the Maps page, and choose smaller pictures. The whole of Midtown with its materials needs more than 32 GB; without them, in solid view, it runs well."),
        new("A map looks flat in Blender", "The game's lighting is not in the export. Add a sun or a sky picture to the scene; signs, lamps and windows glow by themselves."),
        new("The preview is black or does not start", "Update the graphics driver. If that does not help, turn on Preview in its own window under Settings, Debug."),
    ];

    public IReadOnlyList<HelpPlace> Places =>
    [
        new("Exports", services.Settings.ExportFolder),
        new("Logs", services.LogsFolder),
        new("Settings, index and picture cache", Branding.DataFolder),
    ];

    [ObservableProperty]
    private string? copied;

    /// <summary>The export folder may have changed since the page was last open.</summary>
    public void Refresh()
    {
        Copied = null;
        OnPropertyChanged(nameof(Places));
    }

    [RelayCommand]
    private static void OpenPlace(HelpPlace place)
    {
        Directory.CreateDirectory(place.Path);
        Shell.OpenFolder(place.Path);
    }

    [RelayCommand]
    private async Task CopyReport()
    {
        await ClipboardService.SetTextAsync(services.BuildReport());
        Copied = "Copied. Paste it into the problem you report.";
    }

    [RelayCommand]
    private static void ReportProblem() => Shell.OpenUrl($"{Branding.RepositoryUrl}/issues");

    [RelayCommand]
    private void OpenPlugins() => main.ShowPage(main.Plugins);

    [RelayCommand]
    private void OpenConsole() => main.ShowPage(main.Console);
}
