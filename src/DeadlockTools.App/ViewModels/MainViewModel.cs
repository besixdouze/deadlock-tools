using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeadlockTools.App.Services;
using DeadlockTools.Core;
using DeadlockTools.Core.Heroes;
using DeadlockTools.Core.Props;
using DeadlockTools.Source2.Props;

namespace DeadlockTools.App.ViewModels;

/// <summary>A sidebar entry.</summary>
/// <summary>A page in the sidebar. <paramref name="StartsGroup"/> puts a dividing line above its row.</summary>
public sealed record NavItem(string Label, string IconKey, object Page, bool StartsGroup = false)
{
    /// <summary>What a screen reader says for the row.</summary>
    public override string ToString() => Label;
}

/// <summary>The window: sidebar, the page in view, and the export bar along the bottom.</summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly AppServices services;

    public MainViewModel(AppServices services)
    {
        this.services = services;
        Updates = new UpdatesViewModel(services, this);
        Home = new HomeViewModel(services, this);
        Characters = new CharactersViewModel(services, this);
        Props = new PropsViewModel(services, this);
        Maps = new MapsViewModel(services, this);
        Audio = new AudioViewModel(services, this);
        Exports = new ExportsViewModel(services);
        ExportOptions = new ExportOptionsViewModel(services);
        Plugins = new PluginsViewModel(services);
        Settings = new SettingsViewModel(services, this);
        Console = new ConsoleViewModel(services);
        Help = new HelpViewModel(services, this);
        ExportBar = new ExportBarViewModel(services, this);

        NavItems =
        [
            new NavItem("Home", "IconHome", Home),
            new NavItem("Characters", "IconCharacters", Characters),
            new NavItem("Props", "IconProps", Props),
            new NavItem("Maps", "IconMaps", Maps),
            new NavItem("Audio", "IconAudio", Audio),
            // Three groups: what the game has, what you export and where it goes, and the app itself.
            new NavItem("Exports", "IconExports", Exports, StartsGroup: true),
            new NavItem("Export options", "IconOptions", ExportOptions),
            new NavItem("Plugins", "IconPlugins", Plugins),
            new NavItem("Console", "IconConsole", Console, StartsGroup: true),
            new NavItem("Help", "IconHelp", Help),
            new NavItem("Settings", "IconSettings", Settings),
        ];
        selectedNav = NavItems[0];
        currentPage = Home;
    }

    public string ProductName => Branding.ProductName;

    public string Disclaimer => Branding.Disclaimer;

    public string Version => $"Version {Branding.AppVersion}";

    public HomeViewModel Home { get; }

    public CharactersViewModel Characters { get; }

    /// <summary>Every other model: creatures, crates, pickups, scenery.</summary>
    public PropsViewModel Props { get; }

    public MapsViewModel Maps { get; }

    /// <summary>Voice lines and hero sounds.</summary>
    public AudioViewModel Audio { get; }

    public ExportsViewModel Exports { get; }

    /// <summary>What exports write and how Blender takes them.</summary>
    public ExportOptionsViewModel ExportOptions { get; }

    /// <summary>The programs exports go to.</summary>
    public PluginsViewModel Plugins { get; }

    public SettingsViewModel Settings { get; }

    public HelpViewModel Help { get; }

    /// <summary>The log as it is written.</summary>
    public ConsoleViewModel Console { get; }

    /// <summary>New versions of the app; shown in Settings, and on Home when one is available.</summary>
    public UpdatesViewModel Updates { get; }

    public ExportBarViewModel ExportBar { get; }

    public ObservableCollection<NavItem> NavItems { get; }

    [ObservableProperty]
    private NavItem? selectedNav;

    [ObservableProperty]
    private object currentPage;

    /// <summary>Shown instead of the sidebar pages until the first-run steps are done.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFirstRun))]
    private FirstRunViewModel? firstRun;

    public bool IsFirstRun => FirstRun is not null;

    private HeroViewModel? hero;
    private bool highlightOnly;

    /// <summary>The Audio page reads its list when it is first in view, and falls silent when it is not.</summary>
    partial void OnCurrentPageChanged(object? oldValue, object newValue)
    {
        if (oldValue == Audio)
        {
            Audio.Leave();
        }

        if (newValue == Audio)
        {
            Audio.Enter();
        }
    }

    partial void OnSelectedNavChanged(NavItem? value)
    {
        if (value is null || highlightOnly)
        {
            return;
        }

        CloseHero();
        CurrentPage = value.Page;
        if (value.Page is ExportsViewModel exports)
        {
            exports.Refresh();
        }
        else if (value.Page is HelpViewModel help)
        {
            help.Refresh();
        }
    }

    /// <summary>Finds and opens the game, then shows the first-run steps or Home.</summary>
    public async Task StartAsync()
    {
        _ = Updates.CheckAtStartAsync();
        if (!services.Settings.FirstRunDone)
        {
            FirstRun = new FirstRunViewModel(services, this);
            await FirstRun.DetectAsync();
            return;
        }

        await OpenGameAsync();
    }

    /// <summary>Opens the game from the settings' folder (or Steam) and refreshes every page.</summary>
    public async Task OpenGameAsync()
    {
        await Home.OpenGameAsync();
        if (services.Game.State.Install is { } install)
        {
            services.Fonts.Load(install);
        }

        await Characters.LoadAsync();
        await Props.LoadAsync();
        await Maps.LoadAsync();
        await Audio.ResetAsync();
        Home.RefreshRecentHeroes();
        if (services.Game.State.IsOpen)
        {
            _ = ScanThenPrepareAsync();
        }
    }

    /// <summary>One after the other: both read the game's archives.</summary>
    private async Task ScanThenPrepareAsync()
    {
        await Home.ScanAsync();
        await Props.RefreshAsync();
        await services.PreparePicturesAsync();
    }

    public async Task FinishFirstRunAsync()
    {
        FirstRun = null;
        ShowPage(Characters);
        await OpenGameAsync();
    }

    [RelayCommand]
    public void OpenHero(HeroSummary summary)
    {
        services.UpdateSettings(s => s.WithRecentHero(summary.Id));
        Home.RefreshRecentHeroes();
        OpenModel(summary, Characters);
    }

    /// <summary>Opens a prop on the page heroes use, without what only heroes have.</summary>
    public void OpenProp(PropSummary prop) => OpenModel(PropCatalog.AsAsset(prop), Props);

    private void OpenModel(HeroSummary summary, object list)
    {
        CloseHero();
        hero = new HeroViewModel(services, summary, this);
        CurrentPage = hero;
        // The page belongs to the list it was opened from: highlight that without leaving the page.
        highlightOnly = true;
        ShowPage(list);
        highlightOnly = false;

        _ = hero.LoadAsync();
    }

    [RelayCommand]
    public void BackToList()
    {
        object list = hero is { IsHero: false } ? Props : Characters;
        CloseHero();
        CurrentPage = list;
    }

    /// <summary>
    /// A click on a row of the sidebar. An open hero or prop has its list's row highlighted, so choosing that row changes
    /// no selection: it goes back to the list.
    /// </summary>
    public void ChoosePage(NavItem item)
    {
        if (SelectedNav == item && hero is not null)
        {
            BackToList();
        }
        else
        {
            SelectedNav = item;
        }
    }

    public void ShowPage(object page) => SelectedNav = NavItems.First(n => n.Page == page);

    /// <summary>Settings, at the section the caller is about.</summary>
    public void ShowSettings(SettingsSection section)
    {
        Settings.Section = section;
        ShowPage(Settings);
    }

    /// <summary>The Audio page, at one hero.</summary>
    public void ShowAudio(string heroId)
    {
        Audio.Choose(heroId);
        ShowPage(Audio);
    }

    private void CloseHero()
    {
        if (hero is null)
        {
            return;
        }

        hero.Dispose();
        hero = null;
    }

    public static void Post(Action action) => Dispatcher.UIThread.Post(action);

    public void Dispose()
    {
        CloseHero();
        Audio.Dispose();
        Home.Dispose();
        ExportBar.Dispose();
        Console.Dispose();
    }
}
