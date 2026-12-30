using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeadlockTools.App.Services;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Props;
using Microsoft.Extensions.Logging;

namespace DeadlockTools.App.ViewModels;

/// <summary>
/// Everything in the game besides the heroes: farm creatures, Sinner's Sacrifice, troopers, crates, pickups, scenery.
/// One virtualised list of thousands of cards, in the groups of <see cref="PropKind"/>, searched as you type.
/// </summary>
public sealed partial class PropsViewModel : ObservableObject, ICardPage
{
    private readonly AppServices services;
    private readonly MainViewModel main;
    private readonly ILogger logger;
    private List<PropCardViewModel> all = [];
    private int columns = 6;

    public PropsViewModel(AppServices services, MainViewModel main)
    {
        this.services = services;
        this.main = main;
        logger = services.Loggers.CreateLogger("props");
        Groups = [new PropGroupViewModel(null), .. Enum.GetValues<PropKind>().Select(static k => new PropGroupViewModel(k))];
        group = Groups[0];
        services.PropPictures.Progressed += (_, state) => MainViewModel.Post(() =>
            PicturesText = state.All ? null : $"Drawing pictures ahead: {state.Ready:N0} of {state.Total:N0}");
    }

    /// <summary>All, then the kinds.</summary>
    public IReadOnlyList<PropGroupViewModel> Groups { get; }

    [ObservableProperty]
    private PropGroupViewModel? group;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CardRows))]
    private IReadOnlyList<object> rows = [];

    public IReadOnlyList<object> CardRows => Rows;

    [ObservableProperty]
    private string search = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowGrid), nameof(ShowEmpty), nameof(ShowError))]
    private bool loading = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowGrid), nameof(ShowEmpty), nameof(ShowError))]
    private string? error;

    [ObservableProperty]
    private string countText = "";

    /// <summary>How far drawing ahead has come; null when every picture is there.</summary>
    [ObservableProperty]
    private string? picturesText;

    [ObservableProperty]
    private double cardWidth;

    [ObservableProperty]
    private double cardHeight;

    /// <summary>How far the list was scrolled when the page was left, to come back to the same place from a prop.</summary>
    public double ScrollOffset { get; set; }

    public bool ShowError => !Loading && Error is not null;

    public bool ShowEmpty => !Loading && Error is null && Rows.Count == 0;

    public bool ShowGrid => !Loading && Error is null && Rows.Count > 0;

    public string EmptyText => $"Nothing here matches \"{Search}\".";

    partial void OnSearchChanged(string value)
    {
        ScrollOffset = 0;
        Apply();
    }

    partial void OnGroupChanged(PropGroupViewModel? value)
    {
        // The list box lets go of its selection for a moment when the page comes back.
        if (value is not null)
        {
            ScrollOffset = 0;
            Apply();
        }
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

            var props = await services.Game.ListPropsAsync(CancellationToken.None);
            all = [.. props.Select((p, place) => new PropCardViewModel(p, place, services, logger))];
            logger.LogInformation("{Count} props", all.Count);
        }
        catch (AssetFailureException e)
        {
            Error = $"{FailureKinds.Describe(e.Kind)}: {e.Message}";
            logger.LogError(e, "Listing props failed");
        }
        finally
        {
            Loading = false;
        }

        Apply();
    }

    /// <summary>Lists again after the scan of the game files, which finds what heroes carry. Nothing moves when nothing changed.</summary>
    public async Task RefreshAsync()
    {
        if (Loading || Error is not null || !services.Game.State.IsOpen)
        {
            return;
        }

        try
        {
            var props = await services.Game.ListPropsAsync(CancellationToken.None);
            if (props.Select(static p => (p.Id, p.Name)).SequenceEqual(all.Select(static c => (c.Prop.Id, c.Prop.Name))))
            {
                return;
            }

            logger.LogInformation("{Count} props after the scan, {Before} before", props.Count, all.Count);
            all = [.. props.Select((p, place) => new PropCardViewModel(p, place, services, logger))];
            Apply();
        }
        catch (AssetFailureException e)
        {
            // The list from before stays.
            logger.LogError(e, "Listing props again failed");
        }
    }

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
        var found = all.Where(c => words.All(w => PropRules.Matches(c.Prop, w))).ToLookup(static c => c.Prop.Kind);
        foreach (var g in Groups)
        {
            g.Count = g.Kind is { } kind ? found[kind].Count() : found.Sum(static k => k.Count());
        }

        var next = new List<object>();
        var shown = 0;
        foreach (var kind in Groups.Select(static g => g.Kind).OfType<PropKind>().Where(k => Group?.Kind is not { } only || only == k))
        {
            var cards = found[kind].ToArray();
            shown += cards.Length;
            // One kind alone is named by its chip already.
            if (cards.Length > 0 && Group?.Kind is null)
            {
                next.Add(new PropHeadingViewModel(PropRules.Title(kind), $"{cards.Length:N0}"));
            }

            next.AddRange(cards.Chunk(columns).Select(static c => new PropRowViewModel(c)));
        }

        Rows = next;
        CountText = shown == all.Count ? $"{all.Count:N0} models" : $"{shown:N0} of {all.Count:N0} models";
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(ShowGrid));
        OnPropertyChanged(nameof(ShowEmpty));
    }

    [RelayCommand]
    private void Open(PropCardViewModel card) => main.OpenProp(card.Prop);

    [RelayCommand]
    private void ClearSearch() => Search = "";

    [RelayCommand]
    private void OpenSettings() => main.ShowSettings(SettingsSection.Installation);

    [RelayCommand]
    private Task Retry() => main.OpenGameAsync();
}

/// <summary>A kind of prop to show alone, or all of them, with how many match the search.</summary>
public sealed partial class PropGroupViewModel(PropKind? kind) : ObservableObject
{
    public PropKind? Kind => kind;

    public string Title => kind is { } k ? PropRules.Title(k) : "All";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText), nameof(HasAny))]
    private int count;

    public string CountText => $"{Count:N0}";

    public bool HasAny => Count > 0;

    /// <summary>What a screen reader says for it.</summary>
    public override string ToString() => Title;
}

public sealed record PropHeadingViewModel(string Title, string CountText);

public sealed record PropRowViewModel(IReadOnlyList<PropCardViewModel> Cards) : ICardRow
{
    IReadOnlyList<ICard> ICardRow.Cards => Cards;
}

/// <summary>A prop's card. Its picture is kept only while the card is on screen: there are thousands.</summary>
public sealed partial class PropCardViewModel(PropSummary prop, int place, AppServices services, ILogger logger) : ObservableObject, ICard
{
    private CancellationTokenSource? request;

    public PropSummary Prop => prop;

    public string Name => prop.Name;

    public string ToolTipText => prop.CutOut is { } cut ? $"{(cut.GameName is null ? "" : $"{cut.GameName}\n")}Part of {cut.HeroName}'s model: {prop.ModelPath}"
        : prop.NameIsOfficial ? prop.ModelPath
        : $"{prop.ModelPath}\nThe game has no name for it; this one is made from the file's.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Drawing))]
    private Bitmap? picture;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Drawing))]
    private string? problem;

    public bool Drawing => Picture is null && Problem is null;

    public async void Shown()
    {
        if (!Drawing || request is not null)
        {
            return;
        }

        var mine = request = new CancellationTokenSource();
        var ct = mine.Token;
        try
        {
            var picture = await services.PropPictures.GetAsync(prop, place, ct);
            if (picture is null)
            {
                Problem = "Draws nothing by itself";
                return;
            }

            var bitmap = await Task.Run(() => new Bitmap(new MemoryStream(picture)), CancellationToken.None);
            if (ct.IsCancellationRequested)
            {
                bitmap.Dispose();
                return;
            }

            Picture = bitmap;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            // The service has logged why. The model may still open: its page says what is wrong.
            Problem = "No picture";
            logger.LogDebug(e, "Card of {Prop}", prop.Id);
        }
        finally
        {
            if (ReferenceEquals(request, mine))
            {
                request = null;
            }

            mine.Dispose();
        }
    }

    public void Hidden()
    {
        request?.Cancel();
        request = null;
        var old = Picture;
        Picture = null;
        old?.Dispose();
    }
}
