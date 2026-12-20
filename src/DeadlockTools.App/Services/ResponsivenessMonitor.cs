using System.Diagnostics;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;

namespace DeadlockTools.App.Services;

/// <summary>
/// Measures how late the interface thread runs a 16 ms timer, and logs the worst delay with the process's memory
/// every 30 seconds. A delay over 100 ms is a visible stall and is logged as a warning at once.
/// </summary>
public sealed class ResponsivenessMonitor : IDisposable
{
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(16);
    private static readonly TimeSpan Report = TimeSpan.FromSeconds(30);
    private const double StallMs = 100;

    private readonly ILogger logger;
    private readonly DispatcherTimer timer;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private TimeSpan last;
    private TimeSpan lastReport;
    private double worstMs;

    public ResponsivenessMonitor(ILogger logger)
    {
        this.logger = logger;
        timer = new DispatcherTimer(Tick, DispatcherPriority.Input, OnTick);
        timer.Start();
    }

    /// <summary>The worst delay since start, in milliseconds.</summary>
    public double WorstSinceStartMs { get; private set; }

    private void OnTick(object? sender, EventArgs e)
    {
        var now = clock.Elapsed;
        var late = (now - last - Tick).TotalMilliseconds;
        last = now;
        if (late > worstMs)
        {
            worstMs = late;
        }

        if (late > StallMs)
        {
            logger.LogWarning("Interface thread stalled {Late:0} ms", late);
        }

        if (now - lastReport >= Report)
        {
            using var process = Process.GetCurrentProcess();
            logger.LogInformation("Worst interface delay {Worst:0} ms in the last {Seconds:0} s; working set {WorkingSet} MB, private {Private} MB, managed {Managed} MB",
                worstMs, (now - lastReport).TotalSeconds, process.WorkingSet64 >> 20, process.PrivateMemorySize64 >> 20, GC.GetTotalMemory(false) >> 20);
            WorstSinceStartMs = Math.Max(WorstSinceStartMs, worstMs);
            worstMs = 0;
            lastReport = now;
        }
    }

    public void Dispose() => timer.Stop();
}
