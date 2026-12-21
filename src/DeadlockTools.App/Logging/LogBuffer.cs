using Microsoft.Extensions.Logging;

namespace DeadlockTools.App.Logging;

/// <summary>One log line for the Console page.</summary>
public sealed record LogEntry(long Number, DateTime Time, LogLevel Level, string Category, string Message)
{
    public string TimeText => Time.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

    public string LevelText => Level switch
    {
        LogLevel.Information => "INFO",
        LogLevel.Warning => "WARN",
        LogLevel.Error => "ERROR",
        LogLevel.Critical => "FATAL",
        _ => Level.ToString().ToUpperInvariant(),
    };

    public bool IsWarning => Level == LogLevel.Warning;

    public bool IsError => Level >= LogLevel.Error;
}

/// <summary>
/// The newest log lines in memory, the same ones the log file gets, for the Console page. Any thread may add;
/// readers take what is newer than the last line they saw. Holds at most <see cref="Capacity"/> lines.
/// </summary>
public sealed class LogBuffer : ILoggerProvider
{
    public const int Capacity = 3000;

    private readonly Lock gate = new();
    private readonly Queue<LogEntry> entries = new();
    private long next = 1;

    public ILogger CreateLogger(string categoryName) => new BufferLogger(this, categoryName);

    /// <summary>The lines after <paramref name="afterNumber"/>, oldest first (all kept lines for 0).</summary>
    public IReadOnlyList<LogEntry> Since(long afterNumber)
    {
        lock (gate)
        {
            return entries.Where(e => e.Number > afterNumber).ToList();
        }
    }

    private void Add(LogLevel level, string category, string message)
    {
        lock (gate)
        {
            entries.Enqueue(new LogEntry(next++, DateTime.Now, level, category, message));
            while (entries.Count > Capacity)
            {
                entries.Dequeue();
            }
        }
    }

    public void Dispose()
    {
    }

    private sealed class BufferLogger(LogBuffer buffer, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                var message = formatter(state, exception);
                buffer.Add(logLevel, category, exception is null ? message : $"{message}\n{exception}");
            }
        }
    }
}
