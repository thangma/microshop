using Microsoft.Extensions.Logging;

namespace Shop.Modules.Catalog.Tests;

/// <summary>
/// Keeps the error level log entries of the test host so a failing assertion can quote the real
/// exception. The CI annotations only carry assertion text, so this is how the cause survives.
/// </summary>
internal sealed class RecordingLogs : ILoggerProvider
{
    private readonly List<string> _entries = [];

    /// <summary>The last few error entries, newest last.</summary>
    /// <returns>A single line summary for assertion messages.</returns>
    internal string Snapshot() => string.Join(
        " || ",
        _entries.TakeLast(3).Select(entry => entry.ReplaceLineEndings(" ~ ")));

    /// <summary>Forgets everything, so one test does not see another test's failures.</summary>
    internal void Clear() => _entries.Clear();

    public ILogger CreateLogger(string categoryName) => new Entry(this, categoryName);

    public void Dispose()
    {
        // Nothing to release.
    }

    private void Record(string entry)
    {
        _entries.Add(entry);

        if (_entries.Count > 50)
        {
            _entries.RemoveAt(0);
        }
    }

    private sealed class Entry(RecordingLogs owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);

            if (!IsEnabled(logLevel))
            {
                return;
            }

            owner.Record($"{category}: {formatter(state, exception)} {exception}");
        }
    }
}
