using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Shop.Services.Search.Tests;

/// <summary>
/// Keeps the last few hundred log lines of a test host in memory, so a failed assertion can say what
/// the host itself thought - Wolverine reports an unknown message type at Information, and that line
/// is the difference between "the message never arrived" and "it arrived and was thrown away".
/// </summary>
internal sealed class TestLogCollector : ILoggerProvider
{
    private const int _capacity = 300;

    private readonly ConcurrentQueue<string> _lines = new();

    /// <summary>Everything logged so far, oldest first.</summary>
    internal IReadOnlyCollection<string> Lines => _lines;

    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName) => new Collector(categoryName, _lines);

    /// <inheritdoc />
    public void Dispose()
    {
        // Nothing to release: the queue belongs to the fixture.
    }

    /// <summary>The tail of the log, newest last.</summary>
    /// <param name="count">How many lines to return.</param>
    /// <returns>The last <paramref name="count"/> lines.</returns>
    internal string Tail(int count) =>
        string.Join(" | ", _lines.Reverse().Take(count).Reverse());

    /// <summary>
    /// The lines that mention <paramref name="needle"/>, newest last: HTTP request logging drowns
    /// everything else out, and what a messaging failure needs is the messaging log.
    /// </summary>
    /// <param name="needle">Text to look for, case-insensitive.</param>
    /// <param name="count">How many matching lines to return.</param>
    /// <returns>The matching lines, or a dash when there are none.</returns>
    /// <summary>The first lines that mention <paramref name="needle"/>: discovery happens at startup.</summary>
    /// <param name="needle">Text to look for, case-insensitive.</param>
    /// <param name="count">How many matching lines to return.</param>
    /// <returns>The matching lines, or a dash when there are none.</returns>
    internal string Head(string needle, int count)
    {
        string[] matches = _lines
            .Where(line => line.Contains(needle, StringComparison.OrdinalIgnoreCase))
            .Take(count)
            .ToArray();

        return matches.Length == 0 ? "-" : string.Join(" | ", matches);
    }

    internal string Matching(string needle, int count)
    {
        string[] matches = _lines
            .Where(line => line.Contains(needle, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        return matches.Length == 0
            ? "-"
            : string.Join(" | ", matches.Skip(Math.Max(0, matches.Length - count)));
    }

    private sealed class Collector(string category, ConcurrentQueue<string> lines) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Debug;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel) || formatter is null)
            {
                return;
            }

            string text = formatter(state, exception);

            lines.Enqueue(exception is null
                ? $"{logLevel} {category}: {text}"
                : $"{logLevel} {category}: {text} -- {exception.Message}");

            while (lines.Count > _capacity)
            {
                lines.TryDequeue(out _);
            }
        }
    }
}
