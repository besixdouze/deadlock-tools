using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using DeadlockTools.Core.Blender;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Export;
using DeadlockTools.Core.Heroes;
using DeadlockTools.Core;
using DeadlockTools.Core.Unity;
using DeadlockTools.Core.Unreal;
using DeadlockTools.Source2;
using DeadlockTools.Source2.Vpk;
using DeadlockTools.Source2.Export;
using DeadlockTools.Source2.Heroes;
using Microsoft.Extensions.Logging;

namespace DeadlockTools.App.Services;

/// <summary>Where a package goes once it is written.</summary>
public enum ExportDestination
{
    /// <summary>Nowhere: the files in the export folder are the result.</summary>
    Files,
    Blender,
    Unreal,
    Unity,
}

public enum ExportJobState
{
    Queued,
    Exporting,
    Sending,
    Done,
    /// <summary>Exported; Blender is asking the user about the frame rate before it imports.</summary>
    WaitingForBlender,
    Failed,
    Cancelled,
}

/// <summary>One export, and optionally its send to Blender, Unreal Engine or Unity. Changes arrive on the interface thread.</summary>
public sealed partial class ExportJob : ObservableObject
{
    private CancellationTokenSource? cancel;

    /// <param name="request">What to write; its clips are the paths the hero screen selected.</param>
    /// <param name="import">How Blender takes it, when that is the <paramref name="destination"/>.</param>
    public ExportJob(HeroSummary hero, ExportRequest request, ExportDestination destination, BlenderImportOptions import)
    {
        Hero = hero;
        Request = request;
        Destination = destination;
        Import = import;
    }

    public HeroSummary Hero { get; }

    public ExportRequest Request { get; }

    public IReadOnlyList<string> Clips => Request.Clips;

    public ExportDestination Destination { get; }

    public bool Send => Destination != ExportDestination.Files;

    /// <summary>The destination as the interface writes it.</summary>
    public string DestinationName => Destination switch
    {
        ExportDestination.Unreal => "Unreal Engine",
        ExportDestination.Unity => "Unity",
        _ => "Blender",
    };

    /// <summary>The options of the latest send: sending again takes the ones chosen by then.</summary>
    public BlenderImportOptions Import { get; internal set; }

    public DateTime Created { get; } = DateTime.Now;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive), nameof(IsFinished), nameof(CanRetry), nameof(CanCancel), nameof(CanOpenFolder), nameof(CanSendAgain), nameof(StateText),
        nameof(IsDone), nameof(IsFailed), nameof(IsWaiting), nameof(IconKey))]
    private ExportJobState state = ExportJobState.Queued;

    /// <summary>The real step, e.g. "Textures 14 of 31".</summary>
    [ObservableProperty]
    private string step = "Waiting";

    /// <summary>0 to 1 when the step has a count, else null (an indeterminate bar).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFraction), nameof(Percent))]
    private double? fraction;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanOpenFolder), nameof(CanSendAgain))]
    private ExportResult? result;

    [ObservableProperty]
    private string? message;

    /// <summary>The full error report for "Copy report".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReport))]
    private string? report;

    public ObservableCollection<string> Warnings { get; } = [];

    public bool IsActive => State is ExportJobState.Exporting or ExportJobState.Sending;

    public bool IsFinished => State is ExportJobState.Done or ExportJobState.Failed or ExportJobState.Cancelled or ExportJobState.WaitingForBlender;

    public bool CanCancel => State is ExportJobState.Queued or ExportJobState.Exporting or ExportJobState.Sending;

    public bool CanRetry => State is ExportJobState.Failed or ExportJobState.Cancelled;

    public bool CanOpenFolder => Result is not null;

    public bool CanSendAgain => Result is not null && State is not (ExportJobState.Sending or ExportJobState.Exporting or ExportJobState.Queued);

    public bool IsDone => State == ExportJobState.Done;

    public bool IsFailed => State == ExportJobState.Failed;

    /// <summary>Needs the user: Blender asked a question, or the export was cancelled.</summary>
    public bool IsWaiting => State is ExportJobState.WaitingForBlender or ExportJobState.Cancelled;

    /// <summary>The state's icon in Icons.axaml; the state is always written out next to it.</summary>
    public string IconKey => State switch
    {
        ExportJobState.Done => "IconCheck",
        ExportJobState.Failed => "IconError",
        ExportJobState.WaitingForBlender or ExportJobState.Cancelled => "IconWarning",
        ExportJobState.Sending => "IconSend",
        _ => "IconExports",
    };

    public bool HasFraction => Fraction is not null;

    public double Percent => (Fraction ?? 0) * 100;

    public bool HasReport => Report is not null;

    public string Title => Request.Squares is { } squares ? $"{Hero.Name}, {Plural.Of(squares.Count, "square")}" : Clips.Count == 0 ? Hero.Name : $"{Hero.Name}, {Plural.Of(Clips.Count, "clip")}";

    public string StateText => State switch
    {
        ExportJobState.Queued => "Queued",
        ExportJobState.Exporting => "Exporting",
        ExportJobState.Sending => $"Sending to {DestinationName}",
        ExportJobState.Done => Send ? $"In {DestinationName}" : "Exported",
        ExportJobState.WaitingForBlender => "Blender is asking",
        ExportJobState.Failed => "Failed",
        ExportJobState.Cancelled => "Cancelled",
        _ => State.ToString(),
    };

    internal CancellationToken Begin()
    {
        cancel?.Dispose();
        cancel = new CancellationTokenSource();
        return cancel.Token;
    }

    public void Cancel()
    {
        if (State == ExportJobState.Queued)
        {
            State = ExportJobState.Cancelled;
            Step = "Cancelled before it started";
        }

        cancel?.Cancel();
    }

    internal void Reset()
    {
        State = ExportJobState.Queued;
        Step = "Waiting";
        Fraction = null;
        Message = null;
        Report = null;
        Warnings.Clear();
    }
}

/// <summary>
/// Runs exports one at a time on a worker thread, each with its own read-only game session so browsing never
/// waits for an export. The session closes when the queue is empty, which frees what the export decoded.
/// </summary>
public sealed class ExportQueue(GameService game, BlenderService blender, UnrealService unreal, UnityService unity, ILoggerFactory loggers) : IDisposable
{
    private readonly ILogger logger = loggers.CreateLogger("export");
    private readonly Lock gate = new();
    private readonly Queue<ExportJob> pending = new();
    private Task? worker;
    private bool disposed;

    /// <summary>Every job of this run of the app, newest first. Changed on the interface thread only.</summary>
    public ObservableCollection<ExportJob> Jobs { get; } = [];

    public event EventHandler<ExportJob>? JobFinished;

    public bool IsWorking
    {
        get
        {
            lock (gate)
            {
                return worker is not null;
            }
        }
    }

    public void Enqueue(ExportJob job)
    {
        Dispatcher.UIThread.VerifyAccess();
        Jobs.Insert(0, job);
        Schedule(job);
    }

    public void Retry(ExportJob job)
    {
        Dispatcher.UIThread.VerifyAccess();
        job.Reset();
        Schedule(job);
    }

    /// <summary>Sends a finished package to its destination again; Blender takes it with the options chosen now.</summary>
    public async Task SendAgainAsync(ExportJob job, BlenderImportOptions import)
    {
        if (job.Result is null)
        {
            return;
        }

        job.Import = import;
        var ct = job.Begin();
        await SendAsync(job, job.Result, ct);
    }

    private void Schedule(ExportJob job)
    {
        lock (gate)
        {
            pending.Enqueue(job);
            worker ??= Task.Run(RunAsync);
        }
    }

    private async Task RunAsync()
    {
        GameSession? session = null;
        try
        {
            while (!disposed)
            {
                ExportJob? job;
                lock (gate)
                {
                    if (!pending.TryDequeue(out job))
                    {
                        // Nothing left: free the session and stop until the next job.
                        session?.Dispose();
                        session = null;
                        worker = null;
                        return;
                    }
                }

                if (await OnUi(() => job.State) == ExportJobState.Cancelled)
                {
                    continue;
                }

                var ct = await OnUi(job.Begin);
                await OnUi(() =>
                {
                    job.State = ExportJobState.Exporting;
                    job.Step = "Opening the game files";
                });

                ExportResult? result = null;
                try
                {
                    var install = game.State.Install ?? throw new AssetFailureException(FailureKind.GameNotFound, "game", game.State.Problem ?? "The game is not open.");
                    session ??= GameSession.Open(install, loggers.CreateLogger("vrf"));
                    var overrides = game.State.Overrides?.File;
                    var exporter = new GltfPackageExporter(session, new HeroCatalog(session, overrides), overrides);
                    var progress = new Progress<JobProgress>(p => Post(() =>
                    {
                        job.Step = p.ToString();
                        job.Fraction = p.Current is { } c && p.Total is { } t && t > 0 ? (double)c / t : null;
                    }));

                    logger.LogInformation("Exporting {Hero} with {Clips} clips to {Folder}", job.Hero.Id, job.Clips.Count, job.Request.OutputFolder);
                    result = await exporter.ExportAsync(job.Request, progress, ct).ConfigureAwait(false);
                    logger.LogInformation("Exported {Folder} in {Seconds:0.0} s with {Warnings} warnings", result.PackageFolder, result.Elapsed.TotalSeconds, result.Warnings.Count);
                }
                catch (OperationCanceledException)
                {
                    await OnUi(() =>
                    {
                        job.State = ExportJobState.Cancelled;
                        job.Step = "Cancelled; no package was left behind";
                        job.Fraction = null;
                    });
                    Finished(job);
                    continue;
                }
                catch (Exception e)
                {
                    logger.LogError(e, "Export of {Hero} failed", job.Hero.Id);
                    await OnUi(() => Fail(job, e, job.Hero.Kind switch
                    {
                        AssetKind.Hero => $"export {job.Hero.Id} --clips {string.Join(',', job.Clips)}",
                        AssetKind.Map => $"export {job.Hero.Id} --map",
                        _ => $"export {job.Hero.Id} --prop",
                    }));
                    Finished(job);
                    continue;
                }

                await OnUi(() =>
                {
                    job.Result = result;
                    foreach (var warning in result.Warnings)
                    {
                        job.Warnings.Add(warning);
                    }

                    job.Fraction = 1;
                    job.Step = $"Exported in {result.Elapsed.TotalSeconds:0.0} s, {result.FileCount} files, {result.TotalBytes / 1024.0 / 1024.0:0.0} MB";
                    if (!job.Send)
                    {
                        job.State = ExportJobState.Done;
                    }
                });

                if (job.Send)
                {
                    await SendAsync(job, result, ct).ConfigureAwait(false);
                }

                Finished(job);
            }
        }
        catch (Exception e)
        {
            logger.LogCritical(e, "The export queue stopped");
            session?.Dispose();
            lock (gate)
            {
                worker = null;
            }
        }
    }

    private async Task SendAsync(ExportJob job, ExportResult result, CancellationToken ct)
    {
        await OnUi(() =>
        {
            job.State = ExportJobState.Sending;
            job.Step = $"Sending to {job.DestinationName}";
            job.Fraction = null;
        });

        try
        {
            var progress = new Progress<string>(step => Post(() => job.Step = step));
            if (job.Destination == ExportDestination.Unreal)
            {
                var imported = await unreal.SendAsync(result.ManifestPath, progress, ct).ConfigureAwait(false);
                await OnUi(() => Finish(job, imported.Warnings, imported.Imported, imported.Describe(), $"In the Content Browser: {imported.Folder}.",
                    FailureKind.UnrealImport, imported.Error ?? imported.Status));
                return;
            }

            if (job.Destination == ExportDestination.Unity)
            {
                var imported = await unity.SendAsync(result.ManifestPath, progress, ct).ConfigureAwait(false);
                await OnUi(() => Finish(job, imported.Warnings, imported.Imported, imported.Describe(), $"In the Project window: {imported.Prefab}. Drag it into a scene.",
                    FailureKind.UnityImport, imported.Error ?? imported.Status));
                return;
            }

            var answer = await blender.SendAsync(result.ManifestPath, job.Import, progress, ct).ConfigureAwait(false);
            await OnUi(() =>
            {
                foreach (var warning in answer.Warnings.Where(w => !job.Warnings.Contains(w)))
                {
                    job.Warnings.Add(warning);
                }

                if (answer.NeedsAnswer)
                {
                    job.State = ExportJobState.WaitingForBlender;
                    job.Step = "Blender is asking about the frame rate";
                    job.Message = $"{answer.Error} Answer in Blender, or choose a frame rate rule in Export options and send again.";
                }
                else if (!answer.Imported)
                {
                    job.State = ExportJobState.Failed;
                    job.Step = "Blender did not import the package";
                    job.Message = $"{FailureKinds.Describe(FailureKind.BlenderImport)}: {answer.Error ?? answer.Status}";
                }
                else
                {
                    job.State = ExportJobState.Done;
                    job.Step = $"In Blender as \"{answer.Collection}\": {answer.Describe()}";
                    job.Message = answer.StartAction is null ? null : $"Playing {answer.StartAction} at {answer.Fps:0.###} fps.";
                }
            });
        }
        catch (OperationCanceledException)
        {
            await OnUi(() =>
            {
                job.State = ExportJobState.Cancelled;
                job.Step = "Send cancelled; the package is on disk";
            });
        }
        catch (Exception e) when (e is BlenderLinkException or UnrealLinkException or UnityLinkException or HttpRequestException or IOException)
        {
            logger.LogWarning(e, "Send of {Hero} failed", job.Hero.Id);
            await OnUi(() =>
            {
                job.State = ExportJobState.Failed;
                job.Step = "Not sent; the package is on disk";
                job.Message = e.Message;
            });
        }
    }

    /// <summary>The end of a send to a game engine: done with where to find the hero, or failed with the editor's reason.</summary>
    private static void Finish(ExportJob job, List<string> warnings, bool imported, string made, string where, FailureKind failure, string reason)
    {
        foreach (var warning in warnings.Where(w => !job.Warnings.Contains(w)))
        {
            job.Warnings.Add(warning);
        }

        job.State = imported ? ExportJobState.Done : ExportJobState.Failed;
        job.Step = imported ? made : $"{job.DestinationName} did not import the package";
        job.Message = imported ? where : $"{FailureKinds.Describe(failure)}: {reason}";
    }

    private void Fail(ExportJob job, Exception e, string context)
    {
        job.State = ExportJobState.Failed;
        job.Fraction = null;
        job.Step = e is AssetFailureException asset ? FailureKinds.Describe(asset.Kind) : "Export failed";
        job.Message = e is AssetFailureException failure ? $"{e.Message} {FailureKinds.Remedy(failure.Kind)}" : e.Message;
        job.Report = ErrorReport.Build(e, game.State.Install?.Build, ParserInfo.Description, context);
    }

    private void Finished(ExportJob job) => Post(() => JobFinished?.Invoke(this, job));

    private static void Post(Action action) => Dispatcher.UIThread.Post(action);

    private static async Task OnUi(Action action) => await Dispatcher.UIThread.InvokeAsync(action);

    private static async Task<T> OnUi<T>(Func<T> func) => await Dispatcher.UIThread.InvokeAsync(func);

    public void Dispose()
    {
        disposed = true;
        Dispatcher.UIThread.VerifyAccess();
        foreach (var job in Jobs)
        {
            job.Cancel();
        }
    }
}
