using System.Globalization;
using System.Text;

namespace Cv.Server.Errors;

/// <summary>
/// The log of the server part in a file, for the Windows program (which has no console): every warning and error of the server - unexpected
/// errors with their exception text and the "Fehler-ID" the user saw - goes to <c>&lt;data&gt;/logs/server.log</c>. The file is rolled over at
/// 1 MB (one old copy <c>server.log.1</c>), like the program's own <c>desktop.log</c>. A write that fails never disturbs the server.
/// </summary>
internal sealed class ServerLogFileProvider : ILoggerProvider
{
    public const long DefaultMaxBytes = 1024 * 1024;

    private readonly Lock _gate = new();
    private readonly string _file;
    private readonly LogLevel _minimumLevel;
    private readonly long _maxBytes;

    public ServerLogFileProvider(string file, LogLevel minimumLevel = LogLevel.Warning, long maxBytes = DefaultMaxBytes)
    {
        _file = file;
        _minimumLevel = minimumLevel;
        _maxBytes = maxBytes;
    }

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    public void Dispose()
    {
    }

    private void Write(string line)
    {
        try
        {
            lock (_gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                RollOver();
                File.AppendAllText(_file, line, new UTF8Encoding(false));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Logging must never take the server down
        }
    }

    /// <summary>
    /// Moves a full log to <c>server.log.1</c>. A rollover that does not work (the old copy is open in an editor, no right to replace it) must not cost
    /// the line being written, so it has its own handler: the line is appended either way and the file just grows until the next try.
    /// </summary>
    private void RollOver()
    {
        try
        {
            if (File.Exists(_file) && new FileInfo(_file).Length > _maxBytes) File.Move(_file, _file + ".1", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Try again with the next line
        }
    }

    private sealed class FileLogger(ServerLogFileProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= owner._minimumLevel && logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var level = logLevel >= LogLevel.Error ? "FEHLER" : "WARN ";
            var text = new StringBuilder()
                .Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))
                .Append(' ').Append(level).Append(' ')
                .Append(category).Append(": ").Append(formatter(state, exception))
                .AppendLine();
            // The full exception (with stack trace) belongs here and nowhere else: the answer to the browser never carries it
            if (exception is not null) text.AppendLine(exception.ToString());
            owner.Write(text.ToString());
        }
    }
}
