using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeadlockTools.App.Services;
using DeadlockTools.Core;
using DeadlockTools.Core.Audio;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Export;
using DeadlockTools.Core.Settings;
using Microsoft.Extensions.Logging;

namespace DeadlockTools.App.ViewModels;

/// <summary>
/// What every character says, with its text: choose who, choose what it is for or search, click a line to hear it. The
/// list is read when the page is first opened, not at start-up: it is 90,000 names and their subtitles.
/// </summary>
public sealed partial class AudioViewModel : ObservableObject, IDisposable
{
    /// <summary>How many sounds are measured at a time: other reads get their turn in between.</summary>
    private const int LengthBatch = 150;

    private readonly AppServices services;
    private readonly MainViewModel main;
    private readonly ILogger logger;
    private readonly SoundPlayer player = new();
    private readonly DispatcherTimer clock;
    private readonly DispatcherTimer volumeSaver;
    private IReadOnlyList<Speaker> all = [];
    private SpeakerSounds? sounds;
    private PcmSound? playing;
    private Dictionary<SoundLine, SoundRowViewModel> rowOf = [];
    private CancellationTokenSource? speakerWork;
    private CancellationTokenSource? export;
    private Queue<SoundRowViewModel> next = [];
    private string? wanted;
    private int playRequest;
    private Task opening = Task.CompletedTask;
    private bool open;
    private bool stale = true;
    private bool showUnreleased;
    private bool positionFromPlayer;

    public AudioViewModel(AppServices services, MainViewModel main)
    {
        this.services = services;
        this.main = main;
        logger = services.Loggers.CreateLogger("audio");
        volume = services.Settings.SoundVolume;
        player.Volume = volume;
        player.Ended += sound => MainViewModel.Post(() => OnEnded(sound));
        format = FormatChoices.First(c => c.Value == services.Settings.SoundFormat);
        showUnreleased = services.Settings.ShowUnreleased;
        services.SettingsChanged += OnSettingsChanged;
        clock = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, (_, _) => ReadPosition());
        clock.Stop();
        volumeSaver = new DispatcherTimer(TimeSpan.FromMilliseconds(600), DispatcherPriority.Background, (_, _) => SaveVolume());
        volumeSaver.Stop();
    }

    public static IReadOnlyList<Choice<SoundFormat>> FormatChoices { get; } =
    [
        new("MP3", SoundFormat.Original),
        new("WAV", SoundFormat.Wav),
    ];

    /// <summary>The characters, a heading, then the patrons, shopkeepers and others.</summary>
    [ObservableProperty]
    private IReadOnlyList<object> speakers = [];

    [ObservableProperty]
    private SpeakerViewModel? speaker;

    /// <summary>All, then the groups this speaker has.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowGroups))]
    private IReadOnlyList<SoundGroupViewModel> groups = [];

    [ObservableProperty]
    private SoundGroupViewModel? group;

    /// <summary>Headings and lines, from the top.</summary>
    [ObservableProperty]
    private IReadOnlyList<object> rows = [];

    [ObservableProperty]
    private string search = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPage), nameof(ShowError))]
    private bool loading = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPage), nameof(ShowError))]
    private string? error;

    /// <summary>How many lines are in the list now: what the export button takes.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty), nameof(ExportText))]
    [NotifyCanExecuteChangedFor(nameof(ExportShownCommand))]
    private int shownCount;

    [ObservableProperty]
    private Choice<SoundFormat> format;

    /// <summary>The line in the player, playing or not.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNow))]
    private SoundRowViewModel? now;

    [ObservableProperty]
    private bool isPlaying;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TimeText))]
    private double position;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TimeText))]
    private double length;

    [ObservableProperty]
    private double volume;

    [ObservableProperty]
    private string? playProblem;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowResult))]
    [NotifyCanExecuteChangedFor(nameof(ExportShownCommand), nameof(ExportLineCommand))]
    private bool isExporting;

    [ObservableProperty]
    private double exportProgress;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowResult))]
    private string? exportResult;

    [ObservableProperty]
    private Tone exportTone;

    private string? exportedFolder;

    public bool ShowPage => !Loading && Error is null;

    public bool ShowError => !Loading && Error is not null;

    public bool ShowEmpty => ShownCount == 0;

    public bool ShowGroups => Groups.Count > 2;

    public bool HasNow => Now is not null;

    public bool ShowResult => !IsExporting && ExportResult is not null;

    public string ExportText => ShownCount == 1 ? "Export 1 sound" : $"Export {ShownCount:N0} sounds";

    public string EmptyText => $"Nothing {Speaker?.Name} says matches \"{Search}\".";

    /// <summary>Tenths, as in the list, because most lines take a second or two.</summary>
    public string TimeText => Length >= 60 ? $"{Clock(Position)} / {Clock(Length)}" : $"{Position:0.0} / {Length:0.0} s";

    internal static string Clock(double seconds) => $"{(int)seconds / 60}:{(int)seconds % 60:00}";

    partial void OnSearchChanged(string value) => Apply();

    partial void OnGroupChanged(SoundGroupViewModel? value)
    {
        // The list box lets go of its selection for a moment when its items change.
        if (value is not null)
        {
            Apply();
        }
    }

    partial void OnSpeakerChanged(SpeakerViewModel? value)
    {
        if (value is not null)
        {
            _ = LoadSpeakerAsync(value);
        }
    }

    partial void OnFormatChanged(Choice<SoundFormat> value)
    {
        // The box is empty for a moment while its page is made.
        if (value is not null && value.Value != services.Settings.SoundFormat)
        {
            services.UpdateSettings(s => s with { SoundFormat = value.Value });
        }
    }

    partial void OnVolumeChanged(double value)
    {
        player.Volume = value;
        volumeSaver.Stop();
        volumeSaver.Start();
    }

    partial void OnPositionChanged(double value)
    {
        if (!positionFromPlayer)
        {
            player.Seek(value);
        }
    }

    partial void OnNowChanged(SoundRowViewModel? oldValue, SoundRowViewModel? newValue)
    {
        oldValue?.SetState(current: false, playing: false);
        newValue?.SetState(current: true, IsPlaying);
    }

    partial void OnIsPlayingChanged(bool value)
    {
        Now?.SetState(current: true, value);
        clock.IsEnabled = value;
    }

    private void SaveVolume()
    {
        volumeSaver.Stop();
        services.UpdateSettings(s => s with { SoundVolume = Volume });
    }

    private void OnSettingsChanged(object? sender, AppSettings settings)
    {
        if (settings.ShowUnreleased != showUnreleased)
        {
            showUnreleased = settings.ShowUnreleased;
            ListSpeakers();
        }
    }

    /// <summary>The page comes into view.</summary>
    public void Enter()
    {
        open = true;
        if (stale)
        {
            _ = LoadAsync();
        }
    }

    /// <summary>Another page comes into view: nothing goes on playing unseen.</summary>
    public void Leave()
    {
        open = false;
        next.Clear();
        PausePlaying();
    }

    /// <summary>The game was opened, perhaps from another folder: what was read before no longer counts.</summary>
    public async Task ResetAsync()
    {
        stale = true;
        Loading = true;
        if (open)
        {
            await LoadAsync();
        }
    }

    /// <summary>The page at one hero: from the hero's own page.</summary>
    public void Choose(string heroId)
    {
        wanted = heroId;
        PlayProblem = null;
        Search = "";
        if (!stale)
        {
            ListSpeakers();
        }
    }

    private async Task LoadAsync()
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

            stale = false;
            var started = System.Diagnostics.Stopwatch.StartNew();
            all = await services.Game.ListSpeakersAsync(CancellationToken.None);
            logger.LogInformation("{Count} speakers with {Sounds} sounds, read in {Ms} ms", all.Count, all.Sum(static s => s.Count), started.ElapsedMilliseconds);
        }
        catch (AssetFailureException e)
        {
            stale = true;
            Error = $"{FailureKinds.Describe(e.Kind)}: {e.Message}";
            logger.LogError(e, "Listing sounds failed");
        }
        finally
        {
            Loading = false;
        }

        ListSpeakers();
    }

    private void ListSpeakers()
    {
        var shown = all
            .Where(s => s.Hero is not { } hero || !services.Game.IsHidden(hero.Id) && (hero.IsReleased || showUnreleased || hero.Id == wanted))
            .Select(s => new SpeakerViewModel(s, s.Hero is { } hero ? main.Characters.Find(hero.Id) : null))
            .ToLookup(static s => s.IsHero);
        var chosen = Speaker?.Speaker.Id;
        Speakers = shown[false].Any() ? [.. shown[true], new SpeakerHeading("Others"), .. shown[false]] : [.. shown[true]];
        Speaker = Speakers.OfType<SpeakerViewModel>().FirstOrDefault(s => wanted is not null && s.Speaker.Hero?.Id == wanted)
            ?? Speakers.OfType<SpeakerViewModel>().FirstOrDefault(s => s.Speaker.Id == chosen)
            ?? Speakers.OfType<SpeakerViewModel>().FirstOrDefault();
        if (wanted is not null && Speaker?.Speaker.Hero?.Id != wanted)
        {
            PlayProblem = $"The game has no voice lines of {main.Characters.Find(wanted)?.Name ?? wanted} yet.";
        }

        wanted = null;
    }

    private async Task LoadSpeakerAsync(SpeakerViewModel who)
    {
        speakerWork?.Cancel();
        var work = speakerWork = new CancellationTokenSource();
        try
        {
            var loaded = await services.Game.LoadSpeakerAsync(who.Speaker, work.Token);
            if (work.IsCancellationRequested)
            {
                return;
            }

            sounds = loaded;
            var names = all.ToDictionary(static s => s.Id, static s => s.Name, StringComparer.Ordinal);
            // What is in the player stays the same row, so the list goes on showing it.
            rowOf = loaded.WithReplies.ToDictionary(static l => l, l => Now?.Line == l ? Now : new SoundRowViewModel(l, names[l.Speaker]));
            var kept = Group?.Kind;
            Groups = [new SoundGroupViewModel(null), .. loaded.Lines.Select(static l => l.Group).Distinct().Order().Select(static g => new SoundGroupViewModel(g))];
            Group = Groups.FirstOrDefault(g => g.Kind == kept) ?? Groups[0];
            await MeasureAsync(work.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (AssetFailureException e)
        {
            Error = $"{FailureKinds.Describe(e.Kind)}: {e.Message}";
            logger.LogError(e, "Listing the sounds of {Speaker} failed", who.Name);
        }
    }

    /// <summary>Reads how long each sound is, in the order of the list.</summary>
    private async Task MeasureAsync(CancellationToken ct)
    {
        var inOrder = sounds!.Conversations.SelectMany(static c => c.Lines).Concat(sounds.Lines).Distinct().Select(l => rowOf[l]).ToList();
        foreach (var batch in inOrder.Chunk(LengthBatch))
        {
            var seconds = await services.Game.ReadSoundSecondsAsync([.. batch.Select(static r => r.Line.Path)], ct);
            ct.ThrowIfCancellationRequested();
            foreach (var (row, length) in batch.Zip(seconds))
            {
                row.Seconds = length;
            }
        }
    }

    private void Apply()
    {
        if (sounds is null || Group is null)
        {
            return;
        }

        var words = Search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        bool Fits(SoundLine line) => words.All(w => SoundRules.Matches(line, w));
        var lines = sounds.Lines.Where(l => l.Group != SoundGroup.Conversations && Fits(l)).ToLookup(static l => l.Group);
        // A conversation is shown whole when one of its lines fits, or the name of who else is in it: a line alone says little.
        var talks = sounds.Conversations.Where(c => words.Length == 0 || words.All(w => c.Title.Contains(w, StringComparison.CurrentCultureIgnoreCase)) || c.Lines.Any(Fits)).ToList();
        foreach (var g in Groups)
        {
            g.Count = g.Kind switch
            {
                null => lines.Sum(static k => k.Count()) + talks.Sum(static c => c.Lines.Count),
                SoundGroup.Conversations => talks.Sum(static c => c.Lines.Count),
                { } kind => lines[kind].Count(),
            };
        }

        var result = new List<object>();
        foreach (var kind in Groups.Select(static g => g.Kind).OfType<SoundGroup>().Where(k => Group.Kind is not { } only || only == k))
        {
            var count = Groups.First(g => g.Kind == kind).Count;
            if (count > 0 && Group.Kind is null && ShowGroups)
            {
                result.Add(new SoundHeading(SoundRules.Title(kind), $"{count:N0}"));
            }

            if (kind != SoundGroup.Conversations)
            {
                result.AddRange(lines[kind].Select(l => rowOf[l]));
                continue;
            }

            foreach (var talk in talks)
            {
                result.Add(new ConversationHeading(talk.Title, [.. talk.Script.Select(l => rowOf[l])]));
                result.AddRange(talk.Lines.Select(l => rowOf[l]));
            }
        }

        Rows = result;
        ShownCount = result.OfType<SoundRowViewModel>().Count();
        OnPropertyChanged(nameof(EmptyText));
    }

    /// <summary>A click on a line: plays it, or pauses it when it is the one playing.</summary>
    [RelayCommand]
    public void Play(SoundRowViewModel row)
    {
        next.Clear();
        if (row == Now && (IsPlaying || Position > 0 && Position < Length))
        {
            TogglePlay();
            return;
        }

        _ = PlayAsync(row);
    }

    /// <summary>A conversation from its first line to its last.</summary>
    [RelayCommand]
    private void PlayConversation(ConversationHeading talk)
    {
        next = new Queue<SoundRowViewModel>(talk.Script);
        PlayNext();
    }

    [RelayCommand]
    public void TogglePlay()
    {
        if (IsPlaying)
        {
            PausePlaying();
        }
        else if (Now is { } row)
        {
            if (Position > 0 && Position < Length)
            {
                player.Resume();
                IsPlaying = true;
            }
            else
            {
                _ = PlayAsync(row);
            }
        }
    }

    private void PausePlaying()
    {
        // A line still being read must not start after this.
        Interlocked.Increment(ref playRequest);
        if (IsPlaying)
        {
            player.Pause();
            IsPlaying = false;
            ReadPosition();
        }
    }

    private bool PlayNext()
    {
        if (!next.TryDequeue(out var row))
        {
            return false;
        }

        _ = PlayAsync(row);
        return true;
    }

    private async Task PlayAsync(SoundRowViewModel row)
    {
        var request = Interlocked.Increment(ref playRequest);
        PlayProblem = null;
        try
        {
            var sound = await services.Game.ReadSoundAsync(row.Line.Path, CancellationToken.None);
            // Another line was clicked while this one was read.
            if (request != playRequest)
            {
                return;
            }

            // The page's own numbers first: the end of a very short sound may be reported right away.
            Now = row;
            SetPosition(0);
            Length = sound.Seconds;
            playing = sound;
            IsPlaying = true;
            await (opening = OpenAsync(sound, request, opening));
        }
        catch (Exception e) when (e is AssetFailureException or SoundOutputException)
        {
            if (request == playRequest)
            {
                next.Clear();
                player.Stop();
                IsPlaying = false;
                PlayProblem = e.Message;
            }

            logger.LogWarning(e, "Could not play {Path}", row.Line.Path);
        }
    }

    /// <summary>
    /// Starts a sound off the interface thread, one after the other. A click that came later, a pause or leaving the page
    /// makes a sound that is not open yet stay silent.
    /// </summary>
    private async Task OpenAsync(PcmSound sound, int request, Task before)
    {
        await before.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await Task.Run(() =>
        {
            if (request != Volatile.Read(ref playRequest))
            {
                return;
            }

            player.Play(sound);
            if (request != Volatile.Read(ref playRequest))
            {
                player.Stop();
            }
        }).ConfigureAwait(false);
    }

    private void OnEnded(PcmSound sound)
    {
        // A line that was clicked as this one ended has taken its place.
        if (!IsPlaying || sound != playing)
        {
            return;
        }

        if (!PlayNext())
        {
            // Paused, not left running: a running output keeps the computer awake.
            player.Pause();
            IsPlaying = false;
            SetPosition(0);
        }
    }

    private void ReadPosition() => SetPosition(Math.Min(player.Position, Length));

    private void SetPosition(double seconds)
    {
        positionFromPlayer = true;
        Position = seconds;
        positionFromPlayer = false;
    }

    private bool CanExportShown() => ShownCount > 0 && !IsExporting;

    private bool CanExport() => !IsExporting;

    /// <summary>Everything in the list: a search, a group, or all of it.</summary>
    [RelayCommand(CanExecute = nameof(CanExportShown))]
    private Task ExportShown() => ExportAsync([.. Rows.OfType<SoundRowViewModel>().Select(static r => r.Line)]);

    [RelayCommand(CanExecute = nameof(CanExport))]
    private Task ExportLine(SoundRowViewModel row) => ExportAsync([row.Line]);

    private async Task ExportAsync(IReadOnlyList<SoundLine> lines)
    {
        if (sounds is not { } of)
        {
            return;
        }

        IsExporting = true;
        ExportProgress = 0;
        ExportResult = null;
        using var stop = export = new CancellationTokenSource();
        var folder = SoundExport.SpeakerFolder(services.Settings.ExportFolder, of.Speaker);
        try
        {
            var progress = new Progress<JobProgress>(p => ExportProgress = p.Total is > 0 and var total ? 100.0 * (p.Current ?? 0) / total : 0);
            var result = await services.Game.ExportSoundsAsync(of, lines, services.Settings.ExportFolder, Format.Value, progress, stop.Token);
            var where = lines.Count == 1 ? $"{lines[0].FileName}" : Plural.Of(result.Written, "sound");
            ExportTone = result.Problems.Count > 0 ? Tone.Warning : Tone.Good;
            ExportResult = result.Problems.Count == 0
                ? $"Exported {where} to {result.Folder}"
                : $"Exported {where} to {result.Folder}. {Plural.Of(result.Problems.Count, "sound")} could not be read; the Console says why.";
        }
        catch (OperationCanceledException)
        {
            ExportTone = Tone.Warning;
            ExportResult = $"Stopped. What was exported by then is in {folder}";
        }
        catch (Exception e) when (e is AssetFailureException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ExportTone = Tone.Error;
            ExportResult = $"The export failed: {e.Message}";
            logger.LogError(e, "Exporting sounds of {Speaker} failed", of.Speaker.Name);
        }
        finally
        {
            exportedFolder = folder;
            export = null;
            IsExporting = false;
        }
    }

    [RelayCommand]
    private void StopExport() => export?.Cancel();

    [RelayCommand]
    private void OpenExported()
    {
        if (exportedFolder is { } folder)
        {
            Shell.OpenFolder(folder);
        }
    }

    [RelayCommand]
    private void CloseResult() => ExportResult = null;

    [RelayCommand]
    private void ClearSearch() => Search = "";

    [RelayCommand]
    private void OpenSettings() => main.ShowSettings(SettingsSection.Installation);

    [RelayCommand]
    private Task Retry() => main.OpenGameAsync();

    public void Dispose()
    {
        services.SettingsChanged -= OnSettingsChanged;
        speakerWork?.Cancel();
        export?.Cancel();
        clock.Stop();
        if (volumeSaver.IsEnabled)
        {
            SaveVolume();
        }

        player.Dispose();
    }
}

/// <summary>A row of the list on the left.</summary>
/// <param name="card">The hero's card on the Characters page, for its portrait; null for the others.</param>
public sealed class SpeakerViewModel(Speaker speaker, HeroCardViewModel? card)
{
    public Speaker Speaker => speaker;

    public HeroCardViewModel? Card => card;

    public string Name => speaker.Name;

    public bool IsHero => speaker.Hero is not null;

    /// <summary>What typing in the list jumps to.</summary>
    public override string ToString() => Name;
}

public sealed record SpeakerHeading(string Title)
{
    public override string ToString() => Title;
}

/// <summary>A group of sounds to show alone, or all of them, with how many match the search.</summary>
public sealed partial class SoundGroupViewModel(SoundGroup? kind) : ObservableObject
{
    public SoundGroup? Kind => kind;

    public string Title => kind is { } k ? SoundRules.Title(k) : "All";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText), nameof(HasAny))]
    private int count;

    public string CountText => $"{Count:N0}";

    public bool HasAny => Count > 0;

    public override string ToString() => Title;
}

public sealed record SoundHeading(string Title, string CountText)
{
    public override string ToString() => Title;
}

/// <summary>Who a conversation is with, and its lines in the order they are said.</summary>
public sealed record ConversationHeading(string Title, IReadOnlyList<SoundRowViewModel> Script)
{
    public override string ToString() => Title;
}

/// <summary>One line in the list.</summary>
public sealed partial class SoundRowViewModel(SoundLine line, string speakerName) : ObservableObject
{
    public SoundLine Line => line;

    /// <summary>What is said; for sounds without words, what they are.</summary>
    public string Text => line.Text ?? line.Title;

    public bool HasText => line.Text is not null;

    public bool HasNoText => !HasText;

    /// <summary>Who says it, where more than one person speaks.</summary>
    public string? Who => line.Conversation is null ? null : speakerName;

    /// <summary>What it is for, on the right. A conversation's heading says it already, and so does a sound without words.</summary>
    public string? About => HasText && line.Conversation is null ? line.Title : null;

    public string PlayerText => $"{speakerName}: {Text.ReplaceLineEndings(" ")}";

    public string ToolTipText => $"{line.Title}\n{line.Path}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LengthText))]
    private double? seconds;

    /// <summary>Tenths, because most lines take a second or two.</summary>
    public string? LengthText => Seconds switch
    {
        null => null,
        <= 0 => "empty",
        >= 60 and var s => AudioViewModel.Clock(s),
        { } s => $"{s:0.0} s",
    };

    [ObservableProperty]
    private bool isCurrent;

    [ObservableProperty]
    private bool isPlaying;

    /// <summary>What a screen reader says for the row.</summary>
    public override string ToString() => PlayerText;

    internal void SetState(bool current, bool playing)
    {
        IsCurrent = current;
        IsPlaying = playing;
    }
}
