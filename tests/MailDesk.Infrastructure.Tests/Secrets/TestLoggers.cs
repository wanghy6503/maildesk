using Microsoft.Extensions.Logging;
using Serilog.Events;

namespace MailDesk.Infrastructure.Tests.Secrets;

/// <summary>記下每一筆格式化後的日誌，供測試檢查記錄了什麼、沒有記錄什麼。</summary>
internal sealed class RecordingLogger<T> : ILogger<T>
{
    private readonly Lock _gate = new();
    private readonly List<(LogLevel Level, string Message)> _entries = [];

    public IReadOnlyList<(LogLevel Level, string Message)> Entries
    {
        get
        {
            lock (_gate)
            {
                return [.. _entries];
            }
        }
    }

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        lock (_gate)
        {
            _entries.Add((logLevel, formatter(state, exception) + (exception is null ? string.Empty : " | " + exception)));
        }
    }
}

/// <summary>
/// 把 <see cref="ILogger{T}"/> 的事件交給 Serilog 的記錄器，訊息範本與屬性分開傳遞，
/// 與應用程式經由主機整合寫入檔案日誌時的形式相同。
/// </summary>
internal sealed class SerilogBridgeLogger<T>(Serilog.ILogger target) : ILogger<T>
{
    private const string OriginalFormat = "{OriginalFormat}";

    private readonly Serilog.ILogger _target = target.ForContext(Serilog.Core.Constants.SourceContextPropertyName, typeof(T).FullName);

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => _target.IsEnabled(ToSerilog(logLevel));

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        LogEventLevel level = ToSerilog(logLevel);
        if (state is IReadOnlyList<KeyValuePair<string, object?>> { Count: > 0 } values
            && values[^1] is { Key: OriginalFormat, Value: string template })
        {
            object?[] arguments = [.. values.Take(values.Count - 1).Select(pair => pair.Value)];
            _target.Write(level, exception, template, arguments);
        }
        else
        {
            _target.Write(level, exception, "{Message:l}", formatter(state, exception));
        }
    }

    private static LogEventLevel ToSerilog(LogLevel level) => level switch
    {
        LogLevel.Trace => LogEventLevel.Verbose,
        LogLevel.Debug => LogEventLevel.Debug,
        LogLevel.Information => LogEventLevel.Information,
        LogLevel.Warning => LogEventLevel.Warning,
        LogLevel.Error => LogEventLevel.Error,
        _ => LogEventLevel.Fatal,
    };
}
