using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeadlockTools.App.Services;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Heroes;
using Microsoft.Extensions.Logging;

namespace DeadlockTools.App.ViewModels;

/// <summary>
/// The portrait grid: every hero in the user's game files, searched as you type. The grid is a virtualised list of
/// rows, so only the rows on screen exist and only their portraits are decoded.
/// </summary>
public sealed partial class CharactersViewModel : ObservableObject, ICardPage
{
    private readonly AppServices services;
    private readonly MainViewModel main;
    private readonly ILogger logger;
    private List<HeroCardViewModel> all = [];
    private int columns = 6;

    public CharactersViewModel(AppServices services, MainViewModel main)
    {
        this.services = services;
        this.main = main;
        logger = services.Loggers.CreateLogger("characters");
        showUnreleased = services.Settings.ShowUnreleased;
    }

    public ObservableCollection<HeroRowViewModel> Rows { get; } = [];

    IReadOnlyList<object> ICardPage.CardRows => Rows;

    [ObservableProperty]
    private string search = "";

    [ObservableProperty]
    private bool showUnreleased;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowGrid), nameof(ShowEmpty), nameof(ShowError))]
    private bool loading = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowGrid), nameof(ShowEmpty), nameof(ShowError))]
    private string? error;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowGrid), nameof(ShowEmpty))]
    private int shownCount;

    [ObservableProperty]
    private string countText = "";

    public bool ShowError => !Loading && Error is not null;

    public bool ShowEmpty => !Loading && Error is null && ShownCount == 0;

    public bool ShowGrid => !Loading && Error is null && ShownCount > 0;

    public string EmptyText => Search.Length > 0
        ? $"No hero matches \"{Search}\"."
        : ShowUnreleased ? "The game files list no heroes." : "No released heroes. Turn on Show unreleased to see the rest.";

    partial void OnSearchChanged(string value) => Apply();

    partial void OnShowUnreleasedChanged(bool value)
    {
        services.UpdateSettings(s => s with { ShowUnreleased = value });
        Apply();
    }

    public async Task LoadAsync()
    {
        Loading = true;
        Error = null;
        try
        {
            if (!services.Game.State.IsOpen)
            {
                Error = services.Game.State.Problem ?? "The game is not open.";
                return;
            }

            var heroes = await services.Game.ListHeroesAsync(CancellationToken.None);
            all = [.. heroes
                .Where(h => !services.Game.IsHidden(h.Id))
                .OrderBy(static h => h.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(h => new HeroCardViewModel(h, services, logger))];
            logger.LogInformation("{Count} heroes, {Released} released", all.Count, all.Count(static h => h.Hero.IsReleased));
        }
        catch (AssetFailureException e)
        {
            Error = $"{FailureKinds.Describe(e.Kind)}: {e.Message}";
            logger.LogError(e, "Listing heroes failed");
        }
        finally
        {
            Loading = false;
        }

        Apply();
    }

    [ObservableProperty]
    private double cardWidth;

    [ObservableProperty]
    private double cardHeight;

    public void SetCards(int value, double width, double height)
    {
        CardWidth = width;
        CardHeight = height;
        value = Math.Max(1, value);
        if (value != columns)
        {
            columns = value;
            Apply();
        }
    }

    private void Apply()
    {
        var words = Search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var shown = all
            .Where(h => ShowUnreleased || h.Hero.IsReleased)
            .Where(h => words.All(w => h.Name.Contains(w, StringComparison.CurrentCultureIgnoreCase) || h.Hero.Id.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        Rows.Clear();
        for (var i = 0; i < shown.Count; i += columns)
        {
            Rows.Add(new HeroRowViewModel([.. shown.Skip(i).Take(columns)]));
        }

        ShownCount = shown.Count;
        var unreleased = all.Count(static h => !h.Hero.IsReleased);
        CountText = ShowUnreleased
            ? $"{shown.Count} of {all.Count} heroes, {unreleased} unreleased"
            : $"{shown.Count} of {all.Count - unreleased} released heroes";
        OnPropertyChanged(nameof(EmptyText));
    }

    [RelayCommand]
    private void Open(HeroCardViewModel card) => main.OpenHero(card.Hero);

    /// <summary>The card of a hero the game lists, shared with Home so its portrait is read once.</summary>
    public HeroCardViewModel? Find(string heroId) => all.FirstOrDefault(c => string.Equals(c.Hero.Id, heroId, StringComparison.Ordinal));

    [RelayCommand]
    private void ClearSearch() => Search = "";

    [RelayCommand]
    private void OpenSettings() => main.ShowSettings(SettingsSection.Installation);

    [RelayCommand]
    private Task Retry() => main.OpenGameAsync();
}

/// <summary>One row of the grid.</summary>
public sealed record HeroRowViewModel(IReadOnlyList<HeroCardViewModel> Cards) : ICardRow
{
    IReadOnlyList<ICard> ICardRow.Cards => Cards;
}

/// <summary>A hero's card. The portrait is decoded the first time the card is on screen, then cached on disk.</summary>
public sealed partial class HeroCardViewModel(HeroSummary hero, AppServices services, ILogger logger) : ObservableObject, ICard
{
    private bool requested;

    public HeroSummary Hero => hero;

    public string Name => hero.Name;

    public bool IsReleased => hero.IsReleased;

    /// <summary>Why an unreleased hero is not released, in the game's own terms.</summary>
    public string? StateText => hero.IsReleased ? null
        : hero.Disabled ? "Disabled"
        : hero.InDevelopment ? "In development"
        : hero.DevelopmentState?.Replace("EHeroDevState_", "", StringComparison.Ordinal);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPortrait))]
    private Bitmap? portrait;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFallback))]
    private string? portraitProblem;

    /// <summary>The plain card with the name in the block font: the art is missing or unreadable.</summary>
    public bool ShowFallback => PortraitProblem is not null;

    public bool HasPortrait => Portrait is not null;

    /// <summary>The portrait stays: there are only a few dozen, and Home shows the same cards.</summary>
    public void Hidden()
    {
    }

    /// <summary>Starts loading the portrait unless it already has.</summary>
    public async void Shown()
    {
        if (requested)
        {
            return;
        }

        requested = true;
        try
        {
            var png = await services.Game.ReadPortraitAsync(hero, CancellationToken.None);
            if (png is null)
            {
                PortraitProblem = "No portrait in the game files";
                return;
            }

            Portrait = await Task.Run(() => new Bitmap(new MemoryStream(png)));
        }
        catch (Exception e) when (e is AssetFailureException or IOException or InvalidOperationException or ArgumentException)
        {
            PortraitProblem = "Portrait could not be read";
            logger.LogWarning(e, "Portrait of {Hero}", hero.Id);
        }
    }
}
