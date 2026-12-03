using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Tests.Storage.Core;

/// <param name="Time">記錄當時的時間，取自建立記錄器時指定的時間來源。</param>
internal sealed record LogEntry(LogLevel Level, string EventName, string Message, Exception? Exception, DateTimeOffset Time);

/// <summary>記錄所有層級的日誌，並讓測試等到某個事件累計出現指定的次數。</summary>
internal sealed class RecordingLogger<T>(TimeProvider? clock = null) : ILogger<T>
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private readonly List<LogEntry> _entries = [];
    private readonly List<(string EventName, int Count, TaskCompletionSource Reached)> _waiters = [];

    public IReadOnlyList<LogEntry> Entries
    {
        get
        {
            lock (_gate)
            {
                return [.. _entries];
            }
        }
    }

    /// <summary>名稱為 <paramref name="eventName"/> 的紀錄累計達到 <paramref name="count"/> 筆時完成。</summary>
    public Task WaitForAsync(string eventName, int count)
    {
        lock (_gate)
        {
            if (CountOf(eventName) >= count)
            {
                return Task.CompletedTask;
            }

            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.Add((eventName, count, reached));
            return reached.Task;
        }
    }

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        ArgumentNullException.ThrowIfNull(formatter);
        lock (_gate)
        {
            _entries.Add(new LogEntry(logLevel, eventId.Name ?? string.Empty, formatter(state, exception), exception, _clock.GetUtcNow()));
            foreach ((string EventName, int Count, TaskCompletionSource Reached) waiter in _waiters.ToList())
            {
                if (CountOf(waiter.EventName) >= waiter.Count)
                {
                    waiter.Reached.TrySetResult();
                    _waiters.Remove(waiter);
                }
            }
        }
    }

    private int CountOf(string eventName) => _entries.Count(entry => entry.EventName == eventName);
}
