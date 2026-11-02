using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace LumaBeauty.IntegrationTests.Infrastructure;

/// <summary>Collects every log entry emitted by the application under test so tests can inspect it.</summary>
public sealed class CapturedLogs : ILoggerProvider
{
    private readonly ConcurrentQueue<string> _entries = new();

    public IReadOnlyList<string> Entries => _entries.ToArray();

    public string Text => string.Join('\n', _entries);

    public void Clear() => _entries.Clear();

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, _entries);

    public void Dispose()
    {
    }

    private sealed class CapturingLogger : ILogger
    {
        private readonly string _category;
        private readonly ConcurrentQueue<string> _sink;

        public CapturingLogger(string category, ConcurrentQueue<string> sink)
        {
            _category = category;
            _sink = sink;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var message = formatter(state, exception);
            _sink.Enqueue(exception is null
                ? $"{logLevel}|{_category}|{message}"
                : $"{logLevel}|{_category}|{message}\n{exception}");
        }
    }
}
