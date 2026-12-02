using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Shop.Services.Recommendation.Tests;

/// <summary>
/// Keeps the last few hundred log lines of the test host in memory, so a failed assertion can say what
/// the host itself thought - Wolverine says "no known handler" at Information, and that line is the
/// difference between "the message never arrived" and "it arrived and was thrown away".
/// </summary>
internal sealed class TestLogCollector : ILoggerProvider
{
    private const int _capacity = 300;

    private readonly ConcurrentQueue<string> _lines = new();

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
