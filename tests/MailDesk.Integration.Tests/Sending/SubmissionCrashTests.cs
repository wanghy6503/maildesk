using System.Diagnostics;
using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.SubmissionCrashHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Integration.Tests.Sending;

/// <summary>
/// 寄送的當機一致性。子程序以產品的寫入者與寄送狀態機凍結一筆寄送並開始提交，在開始提交的交易中或已經是提交中時被真的強制終止；
/// 以同一個設定檔目錄重新開啟、執行啟動時的復原之後：提交中的寄送是結果待確認、不會被自動重送；
/// 提交中還沒寫入就結束的寄送仍是待送出（那時還沒有建立任何連線），可以照常提交。
/// </summary>
public sealed class SubmissionCrashTests : IDisposable
{
    private static readonly TimeSpan ChildTimeout = TimeSpan.FromSeconds(60);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "maildesk-submission-crash", Guid.NewGuid().ToString("N"));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // 防毒或索引服務暫時開著檔案時留給系統清理暫存目錄
        }
    }

    [Fact]
    public async Task Killed_while_submitting_the_restart_marks_the_submission_unknown_and_never_resends_it()
    {
        await RunUntilPausedAsync(Protocol.PauseWhileSubmitting);
        Assert.Equal("submitting", await ScalarAsync<string>("SELECT state FROM submission"));

        await using Restarted restarted = Restarted.Open(_root);
        int recovered = await restarted.Service.RecoverInterruptedAsync(Token);

        Assert.Equal(1, recovered);
        OutboxEntry entry = Assert.Single(await restarted.Outbox.ListAsync(Token));
        Assert.Equal(SubmissionState.OutcomeUnknown, entry.State);
        Assert.Equal(SubmissionError.Interrupted, entry.LastError);
        Assert.Equal([SubmissionAction.Reconcile, SubmissionAction.ConfirmSent, SubmissionAction.Resend, SubmissionAction.ReturnToDraft], entry.Actions);
        Assert.Empty((await restarted.Service.ReadStartableAsync(entry.Account, Token)).Ready);
        Assert.Equal(new SubmissionNotStartable(SubmissionState.OutcomeUnknown), await restarted.Service.BeginAsync(entry.Id, Token));
        Assert.Equal("submitted", await ScalarAsync<string>("SELECT state FROM draft"));
    }

    [Fact]
    public async Task Killed_before_submitting_was_written_the_restart_finds_it_queued_and_submits_it_normally()
    {
        await RunUntilPausedAsync(Protocol.PauseInBegin);
        Assert.Equal("queued", await ScalarAsync<string>("SELECT state FROM submission"));

        await using Restarted restarted = Restarted.Open(_root);
        int recovered = await restarted.Service.RecoverInterruptedAsync(Token);

        Assert.Equal(0, recovered);
        OutboxEntry entry = Assert.Single(await restarted.Outbox.ListAsync(Token));
        Assert.Equal(SubmissionState.Queued, entry.State);
        Assert.Equal([entry.Id], (await restarted.Service.ReadStartableAsync(entry.Account, Token)).Ready);
        Assert.IsType<SubmissionStarted>(await restarted.Service.BeginAsync(entry.Id, Token));
    }

    /// <summary>執行情境，直到子程序輸出暫停的訊號，然後強制終止它。</summary>
    private async Task RunUntilPausedAsync(string scenario)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(ChildTimeout);
        using Process child = StartHost(scenario);
        Task<string> errors = child.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            while (true)
            {
                string? line = await child.StandardOutput.ReadLineAsync(timeout.Token);
                if (line == Protocol.Paused)
                {
                    break;
                }

                if (line is null)
                {
                    await child.WaitForExitAsync(timeout.Token);
                    Assert.Fail($"The host exited with code {child.ExitCode} before it was killed: {await errors}");
                }
            }
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
            }

            await child.WaitForExitAsync(timeout.Token);
        }
    }

    private Process StartHost(string scenario)
    {
        string assembly = typeof(Protocol).Assembly.Location;
        string host = Path.ChangeExtension(assembly, ".exe");
        ProcessStartInfo start = File.Exists(host) ? new ProcessStartInfo(host) : new ProcessStartInfo("dotnet") { ArgumentList = { assembly } };
        start.ArgumentList.Add(scenario);
        start.ArgumentList.Add(_root);
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        return Process.Start(start) ?? throw new InvalidOperationException("The crash host did not start.");
    }

    private async Task<T> ScalarAsync<T>(string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={Path.Combine(_root, Protocol.DatabaseFile)};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync(Token);
        return (await connection.ExecuteScalarAsync<T>(sql))!;
    }

    /// <summary>以產品的寫入者、讀取端與寄送狀態機重新開啟同一個設定檔目錄，相當於應用程式重新啟動。</summary>
    private sealed class Restarted : IAsyncDisposable
    {
        private readonly StorageWriter _writer;
        private readonly StorageReader _reader;
        private readonly SubmissionChangeNotifier _notifier;

        private Restarted(StorageWriter writer, StorageReader reader, SubmissionChangeNotifier notifier, SubmissionService service, StorageSubmissionReader outbox)
        {
            _writer = writer;
            _reader = reader;
            _notifier = notifier;
            Service = service;
            Outbox = outbox;
        }

        public SubmissionService Service { get; }

        public StorageSubmissionReader Outbox { get; }

        public static Restarted Open(string root)
        {
            var connections = new StorageConnectionFactory(Path.Combine(root, Protocol.DatabaseFile));
            new MigrationRunner(connections, Path.Combine(root, "backups"), StorageSchema.Migrations, TimeProvider.System, NullLogger<MigrationRunner>.Instance).Migrate();
            var writer = new StorageWriter(connections, [new MailStore(TimeProvider.System)], TimeProvider.System, NullLogger<StorageWriter>.Instance);
            var reader = new StorageReader(connections);
            var notifier = new SubmissionChangeNotifier(writer, writer);
            var store = new SubmissionStore(new UnusedDraftParticipant(), notifier, TimeProvider.System, NullLogger<SubmissionStore>.Instance);
            return new Restarted(
                writer,
                reader,
                notifier,
                new SubmissionService(writer, reader, store, TimeProvider.System),
                new StorageSubmissionReader(reader, notifier, TimeProvider.System));
        }

        public ValueTask DisposeAsync()
        {
            _notifier.Dispose();
            _writer.Dispose();
            _reader.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>復原與開始提交都不動草稿；被呼叫就是錯誤。</summary>
    private sealed class UnusedDraftParticipant : IDraftSubmissionParticipant
    {
        public void MarkSubmitted(IWriteTransaction transaction, DraftId draft) => throw new InvalidOperationException("Unexpected draft transition.");

        public void ReturnToEditing(IWriteTransaction transaction, DraftId draft) => throw new InvalidOperationException("Unexpected draft transition.");

        public void CompleteSent(IWriteTransaction transaction, DraftId draft) => throw new InvalidOperationException("Unexpected draft transition.");
    }
}
