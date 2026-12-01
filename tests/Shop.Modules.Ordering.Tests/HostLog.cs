using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Shop.Modules.Ordering.Tests;

/// <summary>
/// Keeps the last warnings and errors of the host in memory. A CI log only keeps the first line of a
/// failing assertion, so the fixture hands these lines to the assertion that timed out: what a
/// handler or the broker reported becomes part of the failure message instead of the log.
/// </summary>
internal sealed class HostLog : ILoggerProvider
{
    private const int _capacity = 50;

    private readonly ConcurrentQueue<string> _lines = new();

    /// <summary>The last lines, oldest first, joined so they fit on one line of a failure message.</summary>
    /// <param name="count">How many lines to keep.</param>
    /// <returns>The lines, or an empty string when the host logged nothing worth keeping.</returns>
    public string Tail(int count) => string.Join(" | ", _lines.TakeLast(count));

    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName) => new Line(categoryName, _lines);

    /// <inheritdoc />
    public void Dispose()
    {
        // Nothing to release: the queue lives and dies with the fixture.
    }

    private sealed class Line(string category, ConcurrentQueue<string> lines) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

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

            string text = $"{logLevel} {category}: {formatter(state, exception)} {exception?.Message}"
                .ReplaceLineEndings(" ");

            lines.Enqueue(text.Length > 300 ? text[..300] : text);

            while (lines.Count > _capacity && lines.TryDequeue(out _))
            {
            }
        }
    }
}
