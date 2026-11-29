using System.Collections.Concurrent;
using System.Text;
using IVRTOP.Dialer.Core.Infrastructure;
using Microsoft.Extensions.Logging;

namespace IVRTOP.Dialer.Infrastructure.Logging;

/// <summary>
/// Minimal, allocation-light rolling file logger: one background writer thread, daily files,
/// 5 MB rollover, 14 days retention. Every line passes through <see cref="LogRedactor"/>.
/// </summary>
[ProviderAlias("File")]
public sealed class RollingFileLoggerProvider : ILoggerProvider
{
    private readonly string _dir;
    private readonly BlockingCollection<string> _queue = new(new ConcurrentQueue<string>(), 20_000);
    private readonly Thread _writer;
    private const long MaxBytes = 5 * 1024 * 1024;

    public RollingFileLoggerProvider(string directory)
    {
        _dir = directory;
        Directory.CreateDirectory(_dir);
        Cleanup();
        _writer = new Thread(WriteLoop) { IsBackground = true, Name = "ivr-log-writer", Priority = ThreadPriority.BelowNormal };
        _writer.Start();
    }

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    internal void Enqueue(string line) => _queue.TryAdd(line); // drop on overload rather than block a SIP thread

    private void WriteLoop()
    {
        StreamWriter? w = null;
        string? currentPath = null;
        foreach (var line in _queue.GetConsumingEnumerable())
        {
            try
            {
                var path = Path.Combine(_dir, $"dialer-{DateTime.Now:yyyyMMdd}.log");
                if (path != currentPath || (w?.BaseStream.Length ?? 0) > MaxBytes)
                {
                    w?.Dispose();
                    if (File.Exists(path) && new FileInfo(path).Length > MaxBytes)
                        File.Move(path, Path.Combine(_dir, $"dialer-{DateTime.Now:yyyyMMdd-HHmmss}.log"));
                    w = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(false)) { AutoFlush = false };
                    currentPath = path;
                }
                w!.WriteLine(line);
                if (_queue.Count == 0) w.Flush();
            }
            catch { /* logging must never crash the app */ }
        }
        w?.Dispose();
    }

    private void Cleanup()
    {
        foreach (var f in Directory.EnumerateFiles(_dir, "dialer-*.log"))
            if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-14)) try { File.Delete(f); } catch { }
    }

    public void Dispose()
    {
        _queue.CompleteAdding();
        _writer.Join(TimeSpan.FromSeconds(2));
    }

    private sealed class FileLogger(RollingFileLoggerProvider p, string category) : ILogger
    {
        private readonly string _short = category[(category.LastIndexOf('.') + 1)..];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Debug;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var msg = LogRedactor.Redact(formatter(state, exception));
            var lvl = logLevel switch { LogLevel.Trace => "TRC", LogLevel.Debug => "DBG", LogLevel.Information => "INF", LogLevel.Warning => "WRN", LogLevel.Error => "ERR", _ => "CRT" };
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {lvl} [{Environment.CurrentManagedThreadId,3}] {_short}: {msg}";
            if (exception is not null) line += Environment.NewLine + LogRedactor.Redact(exception.ToString());
            p.Enqueue(line);
        }
    }
}
