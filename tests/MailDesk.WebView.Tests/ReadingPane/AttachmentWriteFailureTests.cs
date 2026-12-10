using MailDesk.Desktop.Reading;
using MailDesk.Infrastructure.Profiles;
using Microsoft.Extensions.Logging;

namespace MailDesk.WebView.Tests.ReadingPane;

/// <summary>
/// 附件寫到一半失敗或被取消時：不留下檔案、例外照常交給呼叫端，日誌記下原因的型別與錯誤碼（取消不記成錯誤），
/// 而且不含檔名、資料夾與內容。
/// </summary>
public sealed class AttachmentWriteFailureTests : IDisposable
{
    private const string FileName = "季報-機密.pdf";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "maildesk-attachment-write", Guid.NewGuid().ToString("N"));
    private readonly RecordingLogger _logger = new();

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task A_failed_write_removes_the_file_and_logs_the_exception_type_and_code_without_the_path()
    {
        var files = new WpfAttachmentFiles(ProfileLayout.Resolve(_root), _logger);
        string folder = Path.Combine(_root, "saved");
        var failure = new IOException("The device at " + Path.Combine(folder, FileName) + " is not ready.", unchecked((int)0x80070015));

        IOException thrown = await Assert.ThrowsAsync<IOException>(() => files.WriteAsync(
            folder,
            FileName,
            async (stream, token) =>
            {
                await stream.WriteAsync(new byte[] { 1, 2, 3 }, token);
                throw failure;
            },
            TestContext.Current.CancellationToken));

        Assert.Same(failure, thrown);
        Assert.Empty(Directory.GetFiles(folder));
        LogEntry entry = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains(nameof(IOException), entry.Text, StringComparison.Ordinal);
        Assert.Contains("80070015", entry.Text, StringComparison.Ordinal);
        Assert.Null(entry.Exception);
        AssertNoPathOrName(entry, folder);
    }

    [Fact]
    public async Task A_canceled_write_removes_the_file_and_is_not_logged_as_a_failure()
    {
        var files = new WpfAttachmentFiles(ProfileLayout.Resolve(_root), _logger);
        string folder = Path.Combine(_root, "saved");
        using var cancellation = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => files.WriteAsync(
            folder,
            FileName,
            async (stream, token) =>
            {
                await stream.WriteAsync(new byte[] { 1, 2, 3 }, token);
                await cancellation.CancelAsync();
                token.ThrowIfCancellationRequested();
            },
            cancellation.Token));

        Assert.Empty(Directory.GetFiles(folder));
        LogEntry entry = Assert.Single(_logger.Entries);
        Assert.True(entry.Level < LogLevel.Warning, $"A cancellation was logged at {entry.Level}.");
        Assert.Null(entry.Exception);
        AssertNoPathOrName(entry, folder);
    }

    private void AssertNoPathOrName(LogEntry entry, string folder)
    {
        string state = string.Join(" ", entry.State.Select(pair => pair.Key + "=" + pair.Value));
        foreach (string forbidden in new[] { FileName, Path.GetFileNameWithoutExtension(FileName), folder, _root })
        {
            Assert.DoesNotContain(forbidden, entry.Text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(forbidden, state, StringComparison.OrdinalIgnoreCase);
        }
    }

    private sealed record LogEntry(LogLevel Level, string Text, Exception? Exception, IReadOnlyList<KeyValuePair<string, object?>> State);

    private sealed class RecordingLogger : ILogger<WpfAttachmentFiles>
    {
        public List<LogEntry> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            IReadOnlyList<KeyValuePair<string, object?>> pairs = state as IReadOnlyList<KeyValuePair<string, object?>> ?? [];
            Entries.Add(new LogEntry(logLevel, formatter(state, exception), exception, pairs));
        }
    }
}
