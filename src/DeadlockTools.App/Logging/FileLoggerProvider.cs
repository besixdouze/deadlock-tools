using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;

namespace DeadlockTools.App.Logging;

/// <summary>
/// Writes log lines to <c>&lt;folder&gt;\app-yyyyMMdd.log</c>, one file per day, and keeps the newest
/// <see cref="KeptFiles"/>. A file that passes <see cref="MaxFileBytes"/> continues in <c>app-yyyyMMdd-2.log</c>.
/// Writing happens on a background thread, so logging never waits on the disk.
/// </summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    public const int KeptFiles = 14;
    public const long MaxFileBytes = 10 * 1024 * 1024;

    private readonly string folder;
    private readonly BlockingCollection<string> lines = new(boundedCapacity: 10_000);
    private readonly Thread writer;

    public FileLoggerProvider(string folder)
    {
        this.folder = folder;
        Directory.CreateDirectory(folder);
        DeleteOldFiles();
        writer = new Thread(WriteLines) { IsBackground = true, Name = "Log writer" };
        writer.Start();
    }

    /// <summary>The file today's lines go to.</summary>
    public string CurrentFile { get; private set; } = "";

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    internal void Add(string line)
    {
        // A full queue drops the line rather than block the caller.
        lines.TryAdd(line);
    }

    private void WriteLines()
    {
        StreamWriter? stream = null;
        var day = "";
        var part = 1;
        foreach (var line in lines.GetConsumingEnumerable())
        {
            var today = DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            if (stream is null || today != day || stream.BaseStream.Length > MaxFileBytes)
            {
                part = today == day ? part + 1 : 1;
                day = today;
                stream?.Dispose();
                CurrentFile = Path.Combine(folder, part == 1 ? $"app-{day}.log" : $"app-{day}-{part}.log");
                stream = new StreamWriter(new FileStream(CurrentFile, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), Encoding.UTF8)
                {
                    AutoFlush = true,
                };
            }

            stream.WriteLine(line);
        }

        stream?.Dispose();
    }

    private void DeleteOldFiles()
    {
        foreach (var old in new DirectoryInfo(folder).GetFiles("app-*.log")
                     .OrderByDescending(static f => f.LastWriteTimeUtc)
                     .Skip(KeptFiles))
        {
            try
            {
                old.Delete();
            }
            catch (IOException)
            {
                // In use by another copy of the app: it goes next time.
            }
        }
    }

    public void Dispose()
    {
        lines.CompleteAdding();
        writer.Join(TimeSpan.FromSeconds(2));
    }

    private sealed class FileLogger(FileLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var text = new StringBuilder()
                .Append(DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture))
                .Append(' ').Append(Level(logLevel))
                .Append(' ').Append(category)
                .Append(": ").Append(formatter(state, exception));
            if (exception is not null)
            {
                text.AppendLine().Append(exception);
            }

            provider.Add(text.ToString());
        }

        private static string Level(LogLevel level) => level switch
        {
            LogLevel.Trace or LogLevel.Debug => "DEBUG",
            LogLevel.Information => "INFO ",
            LogLevel.Warning => "WARN ",
            LogLevel.Error => "ERROR",
            LogLevel.Critical => "FATAL",
            _ => level.ToString().ToUpperInvariant(),
        };
    }
}
